using System.Globalization;
using System.Text.Json;

namespace EdgeAI.Integration;

/// <summary>Reads adapter settings from JSON and collects every problem, so an administrator sees all of them at once.</summary>
public sealed class SettingsReader(JsonElement root, string path = "")
{
    private readonly List<ConfigurationProblem> _problems = [];

    public IReadOnlyList<ConfigurationProblem> Problems => _problems;

    public ConfigurationValidation Result => new([.. _problems]);

    public bool IsObject => root.ValueKind == JsonValueKind.Object;

    private string Field(string name) => path.Length == 0 ? name : $"{path}.{name}";

    public void Problem(string name, string message) => _problems.Add(new ConfigurationProblem(Field(name), message));

    private bool TryGet(string name, out JsonElement value)
    {
        value = default;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;
    }

    public string Text(string name, string? fallback = null, int maxLength = 512)
    {
        if (!TryGet(name, out var value))
        {
            if (fallback is null)
            {
                Problem(name, "is required.");
            }

            return fallback ?? "";
        }

        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            Problem(name, "must be a text that is not empty.");
            return fallback ?? "";
        }

        var text = value.GetString()!.Trim();
        if (text.Length > maxLength)
        {
            Problem(name, $"must not be longer than {maxLength} characters.");
        }

        return text;
    }

    public string? OptionalText(string name) => TryGet(name, out _) ? Text(name) : null;

    public string OneOf(string name, IReadOnlyList<string> allowed, string? fallback = null)
    {
        var text = Text(name, fallback);
        var match = allowed.FirstOrDefault(a => string.Equals(a, text, StringComparison.OrdinalIgnoreCase));
        if (match is null && text.Length > 0)
        {
            Problem(name, $"must be one of: {string.Join(", ", allowed)}.");
        }

        return match ?? text;
    }

    public int Integer(string name, int min, int max, int? fallback = null)
    {
        if (!TryGet(name, out var value))
        {
            if (fallback is null)
            {
                Problem(name, "is required.");
            }

            return fallback ?? min;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            Problem(name, "must be a whole number.");
            return fallback ?? min;
        }

        if (number < min || number > max)
        {
            Problem(name, string.Create(CultureInfo.InvariantCulture, $"must be between {min} and {max}."));
        }

        return number;
    }

    public double Number(string name, double fallback)
    {
        if (!TryGet(name, out var value))
        {
            return fallback;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
        {
            Problem(name, "must be a number.");
            return fallback;
        }

        return number;
    }

    public bool Flag(string name, bool fallback)
    {
        if (!TryGet(name, out var value))
        {
            return fallback;
        }

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            Problem(name, "must be true or false.");
            return fallback;
        }

        return value.GetBoolean();
    }

    /// <summary>Reads a list of objects; each item gets its own reader whose problems are added to this one.</summary>
    public IReadOnlyList<T> List<T>(string name, Func<SettingsReader, T> read, bool required = true, int maxItems = 500)
    {
        if (!TryGet(name, out var value))
        {
            if (required)
            {
                Problem(name, "is required.");
            }

            return [];
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            Problem(name, "must be a list.");
            return [];
        }

        var items = new List<T>();
        var index = 0;
        foreach (var element in value.EnumerateArray())
        {
            var reader = new SettingsReader(element, $"{Field(name)}[{index++}]");
            if (!reader.IsObject)
            {
                reader.Problem("", "must be an object.");
            }
            else
            {
                items.Add(read(reader));
            }

            _problems.AddRange(reader._problems);
        }

        if (required && index == 0)
        {
            Problem(name, "must have at least one entry.");
        }

        if (index > maxItems)
        {
            Problem(name, $"must not have more than {maxItems} entries.");
        }

        return items;
    }

    /// <summary>A password or key is never written into the settings; the settings name the secret, and this checks that it was supplied.</summary>
    public string? SecretName(string name, IReadOnlyDictionary<string, string> secrets, bool checkPresence)
    {
        var secret = OptionalText(name);
        if (secret is not null && checkPresence && !secrets.ContainsKey(secret))
        {
            Problem(name, $"names the secret \"{secret}\", which has not been supplied.");
        }

        return secret;
    }
}

/// <summary>Finds a value in a JSON document by a path such as <c>data.sensors[0].temperature</c>.</summary>
public static class JsonPath
{
    public static bool IsValid(string path) => path.Length > 0 && Segments(path) is not null;

    public static bool TryFind(JsonElement root, string path, out JsonElement value)
    {
        value = root;
        var segments = Segments(path);
        if (segments is null)
        {
            return false;
        }

        foreach (var (name, index) in segments)
        {
            if (name.Length > 0)
            {
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value))
                {
                    return false;
                }
            }

            if (index is { } i)
            {
                if (value.ValueKind != JsonValueKind.Array || i >= value.GetArrayLength())
                {
                    return false;
                }

                value = value[i];
            }
        }

        return true;
    }

    /// <summary>Turns a JSON value into a metric value. Numbers given as text ("21.5") are accepted for number metrics; nothing else is guessed.</summary>
    public static bool TryRead(JsonElement value, MetricDataType type, out MetricValue result)
    {
        result = MetricValue.None(type);
        switch (type)
        {
            case MetricDataType.Number when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number):
                result = MetricValue.Of(number);
                return true;
            case MetricDataType.Number when value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed):
                result = MetricValue.Of(parsed);
                return true;
            case MetricDataType.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                result = MetricValue.Of(value.GetBoolean());
                return true;
            case MetricDataType.Text when value.ValueKind == JsonValueKind.String:
                result = MetricValue.Of(value.GetString()!);
                return true;
            case MetricDataType.Text when value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                result = MetricValue.Of(value.GetRawText());
                return true;
            default:
                return false;
        }
    }

    private static List<(string Name, int? Index)>? Segments(string path)
    {
        var segments = new List<(string, int?)>();
        foreach (var part in path.Split('.'))
        {
            var open = part.IndexOf('[', StringComparison.Ordinal);
            if (open < 0)
            {
                if (part.Length == 0)
                {
                    return null;
                }

                segments.Add((part, null));
                continue;
            }

            if (!part.EndsWith(']') || !int.TryParse(part.AsSpan(open + 1, part.Length - open - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                return null;
            }

            segments.Add((part[..open], index));
        }

        return segments;
    }
}

/// <summary>A metric taken from a JSON payload (HTTP answer, MQTT message, vendor API).</summary>
public sealed record JsonPoint(string Metric, string Path, MetricDataType DataType, string? Unit, double Scale, double Offset, string? TimestampPath)
{
    public static readonly IReadOnlyList<string> DataTypes = ["number", "boolean", "text"];

    public static JsonPoint Read(SettingsReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var metric = reader.Text("metric", maxLength: 128);
        var path = reader.Text("path");
        if (path.Length > 0 && !JsonPath.IsValid(path))
        {
            reader.Problem("path", "is not a valid path. Example: data.sensors[0].temperature");
        }

        var type = reader.OneOf("dataType", DataTypes, "number") switch { "boolean" => MetricDataType.Boolean, "text" => MetricDataType.Text, _ => MetricDataType.Number };
        var timestamp = reader.OptionalText("timestampPath");
        if (timestamp is not null && !JsonPath.IsValid(timestamp))
        {
            reader.Problem("timestampPath", "is not a valid path.");
        }

        return new JsonPoint(metric, path, type, reader.OptionalText("unit"), reader.Number("scale", 1), reader.Number("offset", 0), timestamp);
    }

    /// <summary>
    /// Takes this metric from a payload. A missing or unusable field gives a reading of quality Bad without a value: the platform
    /// then shows "no value", never a zero.
    /// </summary>
    public SourceReading Extract(JsonElement payload, DateTimeOffset receivedAt)
    {
        var timestamp = receivedAt;
        if (TimestampPath is not null && JsonPath.TryFind(payload, TimestampPath, out var stamp))
        {
            if (stamp.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(stamp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                timestamp = parsed;
            }
            else if (stamp.ValueKind == JsonValueKind.Number && stamp.TryGetInt64(out var unix))
            {
                // Seconds until the year 2286, milliseconds beyond that number.
                timestamp = unix < 10_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds(unix) : DateTimeOffset.FromUnixTimeMilliseconds(unix);
            }
        }

        if (!JsonPath.TryFind(payload, Path, out var found))
        {
            return new SourceReading(Metric, MetricValue.None(DataType), Unit, timestamp, ReadingQuality.Bad, $"The payload has no field \"{Path}\".");
        }

        if (!JsonPath.TryRead(found, DataType, out var value))
        {
            return new SourceReading(Metric, MetricValue.None(DataType), Unit, timestamp, ReadingQuality.Bad, $"The field \"{Path}\" is not a {DataType.ToString().ToLowerInvariant()}.");
        }

        if (value.Number is { } number)
        {
            value = MetricValue.Of(number * Scale + Offset);
        }

        return new SourceReading(Metric, value, Unit, timestamp, ReadingQuality.Good);
    }
}
