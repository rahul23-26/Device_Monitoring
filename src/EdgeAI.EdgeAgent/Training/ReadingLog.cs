using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Training;

/// <summary>Readings of one feature set, oldest first; <see cref="Rows"/> are in the ordinal order of <see cref="Features"/>.</summary>
public sealed record ReadingSet(IReadOnlyList<string> Features, IReadOnlyList<DateTimeOffset> Times, IReadOnlyList<double[]> Rows)
{
    public static readonly ReadingSet Empty = new([], [], []);

    public int Count => Rows.Count;
}

/// <summary>
/// The device's own training dataset: one sensor sample every <see cref="AgentOptions.TrainingReadingSeconds"/> seconds, in CSV files
/// under data/training (header: ts, then the features in ordinal order). A file holds one feature set and starts at most once a day;
/// files older than <see cref="AgentOptions.TrainingKeepDays"/> days are deleted. Written by the inference pipeline, read by the
/// uploader and the trainer; the files are opened for shared reading so they can also be copied while the agent runs.
/// </summary>
public sealed partial class ReadingLog : IDisposable
{
    public const string FilePrefix = "readings-";
    public const int MaxFeatures = 64;

    private readonly string _directory;
    private readonly TimeSpan _every;
    private readonly int _keepDays;
    private readonly bool _enabled;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private StreamWriter? _writer;
    private string? _file;
    private string[] _features = [];
    private DateOnly _fileDay;
    private DateTimeOffset _last = DateTimeOffset.MinValue;
    private DateOnly _pruned;
    private string? _refused;
    private long _written;
    private long? _count;

    public ReadingLog(IOptions<AgentOptions> options, ILogger<ReadingLog> logger)
        : this(options.Value.TrainingDirectory, options.Value.TrainingReadingSeconds, options.Value.TrainingKeepDays, logger, options.Value.Training || options.Value.TrainingUploadReadings) { }

    public ReadingLog(string directory, int everySeconds, int keepDays, ILogger logger, bool enabled = true)
    {
        _directory = directory;
        _every = TimeSpan.FromSeconds(Math.Max(1, everySeconds));
        _keepDays = Math.Max(1, keepDays);
        _logger = logger;
        _enabled = enabled;
    }

    public string Directory => _directory;

    /// <summary>Readings written since the agent started.</summary>
    public long Written => Interlocked.Read(ref _written);

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")]
    private static partial Regex FeatureName();

    /// <summary>Keeps the sample when the last kept one is at least the interval old; the others are dropped.</summary>
    public bool Append(SensorSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (!_enabled)
        {
            return false;
        }

        lock (_lock)
        {
            var since = sample.Ts - _last;
            if (since >= TimeSpan.Zero && since < _every)
            {
                return false;
            }

            var features = sample.Features.Keys.Order(StringComparer.Ordinal).ToArray();
            if (Refused(features) is { } reason)
            {
                if (_refused != reason)
                {
                    _refused = reason;
                    _logger.LogWarning("Sensor readings are not kept for training: {Reason}", reason);
                }

                return false;
            }

            var values = new double[features.Length];
            for (var i = 0; i < features.Length; i++)
            {
                values[i] = sample.Features[features[i]];
                if (!double.IsFinite(values[i]))
                {
                    return false;
                }
            }

            try
            {
                var day = DateOnly.FromDateTime(sample.Ts.UtcDateTime);
                if (_writer is null || day != _fileDay || !features.SequenceEqual(_features, StringComparer.Ordinal))
                {
                    Open(features, sample.Ts);
                }

                var line = new StringBuilder(sample.Ts.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                foreach (var v in values)
                {
                    line.Append(',').Append(v.ToString("R", CultureInfo.InvariantCulture));
                }

                _writer!.WriteLine(line.ToString());
                _last = sample.Ts;
                Interlocked.Increment(ref _written);
                if (_count is { } count)
                {
                    _count = count + 1;
                }

                PruneOnceADay(day);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Cannot write the training readings to {Directory}: {Error}", _directory, ex.Message);
                CloseWriter();
                return false;
            }
        }
    }

    /// <summary>All kept readings of the newest feature set (the one the device delivers now), oldest first.</summary>
    public ReadingSet ReadAll()
    {
        var files = Files();
        if (files.Count == 0)
        {
            return ReadingSet.Empty;
        }

        string[]? features = null;
        var times = new List<DateTimeOffset>();
        var rows = new List<double[]>();
        foreach (var file in files.AsEnumerable().Reverse())
        {
            var header = ReadHeader(file);
            if (header is null)
            {
                continue;
            }

            features ??= header;
            if (!header.SequenceEqual(features, StringComparer.Ordinal))
            {
                break; // older files of another feature set
            }

            var part = ReadFile(file, features.Length, DateTimeOffset.MinValue, int.MaxValue);
            times.InsertRange(0, part.Times);
            rows.InsertRange(0, part.Rows);
        }

        return features is null ? ReadingSet.Empty : new ReadingSet(features, times, rows);
    }

    /// <summary>
    /// Up to <paramref name="max"/> readings taken after <paramref name="after"/>, all of one feature set: those of the oldest file that
    /// has any. The uploader sends them in this order and remembers the time of the last one.
    /// </summary>
    public ReadingSet ReadAfter(DateTimeOffset after, int max)
    {
        foreach (var file in Files())
        {
            if (LastTimeOf(file) is { } last && last <= after)
            {
                continue;
            }

            var header = ReadHeader(file);
            if (header is null)
            {
                continue;
            }

            var part = ReadFile(file, header.Length, after, max);
            if (part.Rows.Count > 0)
            {
                return new ReadingSet(header, part.Times, part.Rows);
            }
        }

        return ReadingSet.Empty;
    }

    /// <summary>Readings kept on the device, of every feature set (counted once, then kept up to date).</summary>
    public long CountAll()
    {
        lock (_lock)
        {
            return _count ??= Files().Sum(file => (long)Math.Max(0, CountLines(file) - 1));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            CloseWriter();
        }
    }

    internal static string? Refused(IReadOnlyList<string> features)
    {
        if (features.Count < 2)
        {
            return "a model needs at least two readings per sample";
        }

        if (features.Count > MaxFeatures)
        {
            return $"the sensors deliver {features.Count} readings per sample, at most {MaxFeatures} are kept";
        }

        return features.FirstOrDefault(f => !FeatureName().IsMatch(f)) is { } bad
            ? $"the reading name '{bad}' has characters other than letters, digits and . _ : -"
            : null;
    }

    private void Open(string[] features, DateTimeOffset ts)
    {
        CloseWriter();
        System.IO.Directory.CreateDirectory(_directory);
        var day = DateOnly.FromDateTime(ts.UtcDateTime);
        var header = "ts," + string.Join(',', features);
        // After a restart the agent continues the newest file when it is today's and has the same feature set (an older one would put
        // readings out of order).
        var file = Files().LastOrDefault() is { } newest
            && Path.GetFileName(newest).StartsWith(FilePrefix + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            && ReadHeader(newest) is { } h && h.SequenceEqual(features, StringComparer.Ordinal) ? newest : null;
        var fresh = file is null;
        file ??= Path.Combine(_directory, $"{FilePrefix}{ts.UtcDateTime:yyyyMMdd-HHmmss}.csv");
        var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        if (fresh || stream.Length == 0)
        {
            _writer.WriteLine(header);
        }

        if (!features.SequenceEqual(_features, StringComparer.Ordinal))
        {
            _logger.LogInformation("Keeping a training reading every {Seconds} s in {File} ({Count} readings: {Features})", _every.TotalSeconds, file, features.Length, string.Join(", ", features));
        }

        _file = file;
        _features = features;
        _fileDay = day;
    }

    private void CloseWriter()
    {
        _writer?.Dispose();
        _writer = null;
        _file = null;
    }

    private void PruneOnceADay(DateOnly today)
    {
        if (_pruned == today)
        {
            return;
        }

        _pruned = today;
        _count = null;
        var oldest = today.AddDays(-_keepDays).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        foreach (var file in Files())
        {
            var name = Path.GetFileName(file);
            if (string.CompareOrdinal(name.Substring(FilePrefix.Length, 8), oldest) < 0 && !string.Equals(file, _file, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(file);
                    _logger.LogInformation("Deleted training readings older than {Days} days: {File}", _keepDays, name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug("Cannot delete {File}: {Error}", name, ex.Message);
                }
            }
        }
    }

    /// <summary>Reading files, oldest first (their names start with the UTC time of their first reading).</summary>
    private List<string> Files()
    {
        if (!System.IO.Directory.Exists(_directory))
        {
            return [];
        }

        return [.. System.IO.Directory.EnumerateFiles(_directory, FilePrefix + "*.csv")
            .Where(f => Path.GetFileName(f).Length >= FilePrefix.Length + 8)
            .Order(StringComparer.Ordinal)];
    }

    private static StreamReader OpenRead(string file) =>
        new(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);

    private static string[]? ReadHeader(string file)
    {
        try
        {
            using var reader = OpenRead(file);
            var header = reader.ReadLine();
            if (header is null || !header.StartsWith("ts,", StringComparison.Ordinal))
            {
                return null;
            }

            var features = header[3..].Split(',');
            return Refused(features) is null ? features : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static DateTimeOffset? LastTimeOf(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = Math.Min(stream.Length, 4096);
            stream.Seek(-size, SeekOrigin.End);
            var buffer = new byte[size];
            stream.ReadExactly(buffer);
            var lines = Encoding.UTF8.GetString(buffer).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var comma = lines[i].IndexOf(',', StringComparison.Ordinal);
                if (comma > 0 && DateTimeOffset.TryParse(lines[i].AsSpan(0, comma), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts))
                {
                    return ts;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // unreadable now: read it as a whole
        }

        return null;
    }

    private static (List<DateTimeOffset> Times, List<double[]> Rows) ReadFile(string file, int width, DateTimeOffset after, int max)
    {
        var times = new List<DateTimeOffset>();
        var rows = new List<double[]>();
        try
        {
            using var reader = OpenRead(file);
            reader.ReadLine();
            while (rows.Count < max && reader.ReadLine() is { } line)
            {
                var parts = line.Split(',');
                if (parts.Length != width + 1
                    || !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
                    || ts <= after)
                {
                    continue; // a line being written, or one sent already
                }

                var row = new double[width];
                var ok = true;
                for (var i = 0; i < width && ok; i++)
                {
                    ok = double.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out row[i]) && double.IsFinite(row[i]);
                }

                if (ok)
                {
                    times.Add(ts);
                    rows.Add(row);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // what could be read counts
        }

        return (times, rows);
    }

    private static long CountLines(string file)
    {
        try
        {
            using var reader = OpenRead(file);
            long count = 0;
            while (reader.ReadLine() is not null)
            {
                count++;
            }

            return count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
