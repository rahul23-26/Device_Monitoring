namespace EdgeAI.Shared.Training;

/// <summary>Limits of one automatic training run. The defaults suit readings taken every 10 seconds.</summary>
/// <param name="HoldoutFraction">The newest part of the readings the model is tested on and not trained on.</param>
/// <param name="MaxFalseAlarmRate">Share of held-out (normal) readings the model may flag; a model above it is rejected.</param>
/// <param name="MaxSamples">Only the newest readings are used: 60,480 = 7 days at one reading every 10 seconds.</param>
/// <param name="MinImprovement">A model replaces a working one only when its false-alarm rate is lower by at least this much.</param>
public sealed record TrainingSettings(
    double HoldoutFraction = 0.2,
    double MaxFalseAlarmRate = 0.02,
    int MaxSamples = 60_480,
    double MinImprovement = 0.005,
    double ExplainedVariance = AutoencoderTrainer.DefaultExplainedVariance)
{
    public static readonly TrainingSettings Default = new();
}

/// <summary>How a model did on readings it was not trained on.</summary>
public sealed record HoldoutResult(int Samples, double Threshold, double FalseAlarmRate, double ScoreMean, double ScoreP99, double ScoreMax);

/// <summary>A trained and tested model, ready to be stored as ONNX.</summary>
public sealed record TrainingOutcome(
    IReadOnlyList<string> Features,
    AutoencoderWeights Weights,
    TrainingReport Report,
    HoldoutResult Holdout,
    IReadOnlyDictionary<string, SensorBaseline.Feature> Baseline,
    byte[] Onnx,
    int TrainingSamples);

/// <summary>A device's readings for shared training: features in ordinal order, rows oldest first.</summary>
public sealed record DeviceReadings(string DeviceCode, IReadOnlyList<string> Features, IReadOnlyList<double[]> Rows);

/// <summary>Result of picking the readings a shared model can use for every device of a group.</summary>
public sealed record SharedFeatureChoice(IReadOnlyList<string> Kept, IReadOnlyList<string> MachineSpecific);

/// <summary>
/// Automatic training with the linear auto-encoder of <see cref="AutoencoderTrainer"/>: the newest readings are held out, the model is
/// trained on the older ones and must flag few of the held-out ones at its own suggested threshold. Used by the agent (a model of the
/// device's own readings) and by the platform (a model shared by devices of one kind).
/// </summary>
public static class ModelTraining
{
    public const int MinimumSamples = 60;

    /// <summary>The model's output for one reading, computed as the ONNX graph does: standardise, encode, decode, mean squared error.</summary>
    public static double Score(AutoencoderWeights weights, IReadOnlyList<double> row)
    {
        ArgumentNullException.ThrowIfNull(weights);
        ArgumentNullException.ThrowIfNull(row);
        var f = weights.Mean.Length;
        var h = weights.Hidden;
        var z = new double[f];
        for (var j = 0; j < f; j++)
        {
            z[j] = (row[j] - weights.Mean[j]) / weights.Scale[j];
        }

        var hidden = new double[h];
        for (var c = 0; c < h; c++)
        {
            double sum = weights.B1[c];
            for (var j = 0; j < f; j++)
            {
                sum += z[j] * weights.W1[(j * h) + c];
            }

            hidden[c] = Math.Max(0, sum);
        }

        double error = 0;
        for (var j = 0; j < f; j++)
        {
            double reconstructed = weights.B2[j];
            for (var c = 0; c < h; c++)
            {
                reconstructed += hidden[c] * weights.W2[(c * f) + j];
            }

            var d = reconstructed - z[j];
            error += d * d;
        }

        return error / f;
    }

    /// <summary>Scores readings with any model and counts how many it would flag at the threshold.</summary>
    public static HoldoutResult Evaluate(Func<double[], double> score, IReadOnlyList<double[]> rows, double threshold)
    {
        ArgumentNullException.ThrowIfNull(score);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return new HoldoutResult(0, threshold, 0, 0, 0, 0);
        }

        var scores = rows.Select(score).Select(s => double.IsFinite(s) ? s : double.MaxValue).Order().ToArray();
        var flagged = scores.Count(s => s > threshold);
        var p99 = scores[Math.Min(scores.Length - 1, (int)(scores.Length * 0.99))];
        return new HoldoutResult(scores.Length, threshold, Math.Round((double)flagged / scores.Length, 4), Math.Round(scores.Average(Clip), 4),
            Math.Round(Clip(p99), 4), Math.Round(Clip(scores[^1]), 4));

        static double Clip(double v) => Math.Min(v, 1e9);
    }

    /// <summary>Splits off the newest readings, trains on the rest and tests on them.</summary>
    public static TrainingOutcome TrainAndTest(IReadOnlyList<string> features, IReadOnlyList<double[]> rows, TrainingSettings? settings = null, string producer = "edgeai-auto-training")
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(rows);
        settings ??= TrainingSettings.Default;
        if (features.Count < 2)
        {
            throw new InvalidOperationException("A model needs at least two readings per sample.");
        }

        var recent = rows.Count > settings.MaxSamples ? rows.Skip(rows.Count - settings.MaxSamples).ToList() : rows;
        if (recent.Count < MinimumSamples)
        {
            throw new InvalidOperationException($"At least {MinimumSamples} samples are needed to train and test, {recent.Count} given.");
        }

        var holdoutCount = Math.Clamp((int)(recent.Count * settings.HoldoutFraction), 10, recent.Count / 2);
        var train = recent.Take(recent.Count - holdoutCount).ToList();
        var holdout = recent.Skip(recent.Count - holdoutCount).ToList();
        var (weights, report) = AutoencoderTrainer.Train(train, features.Count, explainedVariance: settings.ExplainedVariance);
        var result = Evaluate(row => Score(weights, row), holdout, report.SuggestedThreshold);
        var onnx = new OnnxModelBuilder { Weights = weights, ProducerName = producer }.Build();
        return new TrainingOutcome(features, weights, report, result, SensorBaseline.FromSamples(features, train), onnx, train.Count);
    }

    public static bool Passes(HoldoutResult result, TrainingSettings? settings = null) =>
        result.Samples > 0 && result.FalseAlarmRate <= (settings ?? TrainingSettings.Default).MaxFalseAlarmRate;

    /// <summary>
    /// Whether a new model should replace the one in use, both tested on the same newest readings. No model, a model that no longer
    /// fits (too many false alarms), or a clearly better new one: replace. Otherwise the working model stays and nothing is deployed.
    /// </summary>
    public static (bool Replace, string Reason) Compare(HoldoutResult candidate, HoldoutResult? current, TrainingSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        settings ??= TrainingSettings.Default;
        if (!Passes(candidate, settings))
        {
            return (false, $"the new model flagged {candidate.FalseAlarmRate:P1} of the newest normal readings (at most {settings.MaxFalseAlarmRate:P1} allowed)");
        }

        if (current is null)
        {
            return (true, "no model of this device's own readings runs yet");
        }

        if (!Passes(current, settings))
        {
            return (true, $"the model in use flags {current.FalseAlarmRate:P1} of the newest normal readings, the new one {candidate.FalseAlarmRate:P1}");
        }

        return current.FalseAlarmRate - candidate.FalseAlarmRate >= settings.MinImprovement
            ? (true, $"fewer false alarms: {candidate.FalseAlarmRate:P1} instead of {current.FalseAlarmRate:P1}")
            : (false, $"the model in use still fits ({current.FalseAlarmRate:P1} false alarms, the new one {candidate.FalseAlarmRate:P1})");
    }

    /// <summary>
    /// Readings a model shared by several devices can use. Only readings every device has are considered; a reading whose level differs
    /// between devices far more than it varies on each one (disk use, installed memory, process count) describes the machine, not its
    /// behaviour, and would make every device but the average one look abnormal: it is left out.
    /// </summary>
    public static SharedFeatureChoice ChooseSharedFeatures(IReadOnlyList<DeviceReadings> devices, double maxSpreadRatio = 2.0)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (devices.Count == 0)
        {
            return new SharedFeatureChoice([], []);
        }

        var common = devices.Select(d => d.Features).Aggregate((IEnumerable<string>)devices[0].Features, (acc, f) => acc.Intersect(f, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal).ToList();
        var kept = new List<string>();
        var dropped = new List<string>();
        foreach (var feature in common)
        {
            var means = new List<double>();
            var variances = new List<double>();
            foreach (var device in devices)
            {
                var index = IndexOf(device.Features, feature);
                var values = device.Rows.Select(r => r[index]).ToArray();
                if (values.Length < 2)
                {
                    continue;
                }

                var mean = values.Average();
                means.Add(mean);
                variances.Add(values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1));
            }

            if (means.Count < 2)
            {
                kept.Add(feature);
                continue;
            }

            var grand = means.Average();
            var between = Math.Sqrt(means.Sum(m => (m - grand) * (m - grand)) / (means.Count - 1));
            // Same floor as the trainer's: a reading that barely moves on each device must not count as hugely different between them.
            var within = Math.Max(Math.Sqrt(variances.Average()), Math.Max(1e-3, 0.01 * Math.Max(1.0, Math.Abs(grand))));
            (between > maxSpreadRatio * within ? dropped : kept).Add(feature);
        }

        return new SharedFeatureChoice(kept, dropped);
    }

    /// <summary>The columns of <paramref name="rows"/> for <paramref name="wanted"/>, in that order.</summary>
    public static List<double[]> Project(IReadOnlyList<string> features, IReadOnlyList<double[]> rows, IReadOnlyList<string> wanted)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(wanted);
        var indexes = wanted.Select(w => IndexOf(features, w)).ToArray();
        return rows.Select(r => indexes.Select(i => r[i]).ToArray()).ToList();
    }

    /// <summary>A stable short name of a set of readings: the same features give the same key on every device.</summary>
    public static string SchemaKey(IEnumerable<string> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        var text = string.Join('\n', features.Order(StringComparer.Ordinal));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexStringLower(hash.AsSpan(0, 6));
    }

    private static int IndexOf(IReadOnlyList<string> features, string feature)
    {
        for (var i = 0; i < features.Count; i++)
        {
            if (string.Equals(features[i], feature, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new ArgumentException($"The readings have no feature '{feature}'.", nameof(feature));
    }
}
