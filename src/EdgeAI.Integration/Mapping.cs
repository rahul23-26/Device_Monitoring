using System.Globalization;

namespace EdgeAI.Integration;

/// <summary>One element of a model input: which metric fills it and how the device's value is brought to what the model was trained on.</summary>
/// <param name="Unit">The unit the model expects. A reading in another unit is rejected, not converted by guesswork.</param>
/// <param name="Minimum">Values below are rejected as implausible, if set.</param>
public sealed record InputField(string Metric, double Scale = 1, double Offset = 0, string? Unit = null, double? Minimum = null, double? Maximum = null);

/// <summary>
/// How readings of one source device become one input tensor of one model version. Stored per device and model input: a temperature
/// sensor, a POS transaction and a PLC register do not share a format, so nothing here is assumed.
/// </summary>
/// <param name="MaxAge">A reading older than this is not used; the model must not run on stale data.</param>
public sealed record InputMapping(string ModelInput, IReadOnlyList<InputField> Fields, TimeSpan MaxAge, int SchemaVersion = 1);

/// <summary>The declared input of a model, from its ONNX metadata. A dimension of null is dynamic.</summary>
public sealed record ModelInputContract(string Name, string ElementType, IReadOnlyList<long?> Shape);

public sealed record MappingProblem(string Metric, string Code, string Message);

public sealed record MappedInput(string ModelInput, float[]? Values, IReadOnlyList<MappingProblem> Problems)
{
    public bool IsComplete => Values is not null;
}

public static class InputMapper
{
    private static readonly HashSet<string> NumericTypes = new(StringComparer.OrdinalIgnoreCase) { "float", "float32", "double", "float64", "float16", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64" };

    /// <summary>Checks a mapping against the input the model declares, before anything is deployed.</summary>
    public static IReadOnlyList<MappingProblem> Check(InputMapping mapping, ModelInputContract input)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(input);
        var problems = new List<MappingProblem>();
        if (!string.Equals(mapping.ModelInput, input.Name, StringComparison.Ordinal))
        {
            problems.Add(new MappingProblem("", "input_name_mismatch", $"The mapping is for input \"{mapping.ModelInput}\", the model declares \"{input.Name}\"."));
        }

        if (!NumericTypes.Contains(input.ElementType))
        {
            problems.Add(new MappingProblem("", "input_type_not_numeric", $"The model input has element type {input.ElementType}; only numeric inputs can be filled from metrics."));
        }

        if (mapping.Fields.Count == 0)
        {
            problems.Add(new MappingProblem("", "no_fields", "The mapping has no fields."));
        }

        // The batch dimension may be dynamic or 1; the remaining dimensions give the number of values of one sample.
        var features = input.Shape.Count == 0 ? [] : input.Shape.Skip(input.Shape.Count > 1 ? 1 : 0).ToList();
        if (features.Any(d => d is null))
        {
            problems.Add(new MappingProblem("", "input_shape_dynamic", "The model input has a dynamic size beyond the batch; the number of values cannot be checked."));
        }
        else if (features.Count > 0)
        {
            var expected = features.Aggregate(1L, (total, d) => total * d!.Value);
            if (expected != mapping.Fields.Count)
            {
                problems.Add(new MappingProblem("", "field_count_mismatch", string.Create(CultureInfo.InvariantCulture, $"The model input takes {expected} values per sample, the mapping supplies {mapping.Fields.Count}.")));
            }
        }

        foreach (var repeated in mapping.Fields.GroupBy(f => f.Metric, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            problems.Add(new MappingProblem(repeated.Key, "metric_repeated", "The metric is used for more than one field."));
        }

        return problems;
    }

    /// <summary>
    /// Builds the input from the newest envelope of each metric. If a single field has no usable value, no input is produced
    /// and every reason is returned: a missing value is never replaced by zero or by an old one.
    /// </summary>
    public static MappedInput Map(InputMapping mapping, IEnumerable<TelemetryEnvelope> envelopes, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(envelopes);
        var newest = envelopes.GroupBy(e => e.MetricName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.MaxBy(e => e.Timestamp)!, StringComparer.OrdinalIgnoreCase);
        var problems = new List<MappingProblem>();
        var values = new float[mapping.Fields.Count];
        for (var i = 0; i < mapping.Fields.Count; i++)
        {
            var field = mapping.Fields[i];
            if (!newest.TryGetValue(field.Metric, out var envelope))
            {
                problems.Add(new MappingProblem(field.Metric, "metric_missing", "The device has delivered no value for this metric."));
                continue;
            }

            if (envelope.Quality == ReadingQuality.Bad || !envelope.MetricValue.HasValue)
            {
                problems.Add(new MappingProblem(field.Metric, "value_bad", envelope.QualityDetail ?? "The last read of this metric failed."));
                continue;
            }

            if (now - envelope.Timestamp > mapping.MaxAge)
            {
                problems.Add(new MappingProblem(field.Metric, "value_stale", string.Create(CultureInfo.InvariantCulture, $"The last value is {(now - envelope.Timestamp).TotalSeconds:F0} s old; the limit is {mapping.MaxAge.TotalSeconds:F0} s.")));
                continue;
            }

            if (field.Unit is not null && envelope.Unit is not null && !string.Equals(field.Unit, envelope.Unit, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(new MappingProblem(field.Metric, "unit_mismatch", $"The model expects {field.Unit}, the device delivers {envelope.Unit}."));
                continue;
            }

            double? raw = envelope.MetricValue.DataType switch
            {
                MetricDataType.Number => envelope.MetricValue.Number,
                MetricDataType.Boolean => envelope.MetricValue.Flag == true ? 1 : 0,
                _ => null,
            };
            if (raw is not { } number)
            {
                problems.Add(new MappingProblem(field.Metric, "value_not_numeric", "The metric is a text and cannot fill a numeric model input."));
                continue;
            }

            if ((field.Minimum is { } min && number < min) || (field.Maximum is { } max && number > max))
            {
                problems.Add(new MappingProblem(field.Metric, "value_out_of_range", string.Create(CultureInfo.InvariantCulture, $"The value {number:R} is outside the range the mapping accepts.")));
                continue;
            }

            var mapped = number * field.Scale + field.Offset;
            if (!double.IsFinite(mapped) || Math.Abs(mapped) > float.MaxValue)
            {
                problems.Add(new MappingProblem(field.Metric, "value_not_finite", "The value cannot be represented as a number of the model input."));
                continue;
            }

            values[i] = (float)mapped;
        }

        return new MappedInput(mapping.ModelInput, problems.Count == 0 ? values : null, problems);
    }
}
