using System.Globalization;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Logging;

/// <summary>
/// The agent's log in files, one per day: data/logs/agent-yyyyMMdd.log. An agent in the background has no window, so this is
/// where its lines go. Files older than <see cref="KeepDays"/> are removed; past <see cref="MaxBytes"/> a day keeps only warnings and errors.
/// </summary>
public sealed class AgentLogFile : ILoggerProvider
{
    public const int KeepDays = 7;
    public const long MaxBytes = 20L * 1024 * 1024;

    private readonly object _lock = new();
    private readonly TimeProvider _clock;
    private StreamWriter? _writer;
    private DateOnly _day;

    public AgentLogFile(string directory) : this(directory, TimeProvider.System) { }

    public AgentLogFile(string directory, TimeProvider clock)
    {
        Directory = directory;
        _clock = clock;
    }

    public string Directory { get; }

    public static string LogDirectory(string dataDirectory) => Path.Combine(dataDirectory, "logs");

    public static string FileFor(string directory, DateOnly day) => Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"agent-{day:yyyyMMdd}.log"));

    /// <summary>The last lines of today's (or yesterday's) log, for a report about a crash.</summary>
    public static string Tail(string directory, int lines, DateOnly today)
    {
        foreach (var day in new[] { today, today.AddDays(-1) })
        {
            var path = FileFor(directory, day);
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // The end of the file is enough: 64 KiB hold far more than the lines wanted.
                stream.Seek(Math.Max(0, stream.Length - 65536), SeekOrigin.Begin);
                using var reader = new StreamReader(stream);
                var all = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
                return string.Join('\n', all.TakeLast(lines).Select(l => l.TrimEnd('\r')));
            }
            catch (IOException)
            {
                return string.Empty;
            }
        }

        return string.Empty;
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var now = _clock.GetUtcNow();
        lock (_lock)
        {
            try
            {
                var day = DateOnly.FromDateTime(now.ToLocalTime().DateTime);
                if (_writer is null || day != _day)
                {
                    _writer?.Dispose();
                    System.IO.Directory.CreateDirectory(Directory);
                    _writer = new StreamWriter(new FileStream(FileFor(Directory, day), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
                    _day = day;
                    Prune(day);
                }

                if (level < LogLevel.Warning && _writer.BaseStream.Length > MaxBytes)
                {
                    return;
                }

                _writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{now.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ} {Short(level)}: {category}: {message}"));
                if (exception is not null)
                {
                    _writer.WriteLine(exception.ToString());
                }
            }
            catch (IOException)
            {
                // A full disk or a locked file must not stop the agent; the console still has the line.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Removes log files older than <see cref="KeepDays"/> days. Also used by the clean-up when the disk is full, with fewer days.</summary>
    public static long RemoveOlderThan(string directory, DateOnly day)
    {
        long freed = 0;
        if (!System.IO.Directory.Exists(directory))
        {
            return 0;
        }

        foreach (var file in System.IO.Directory.EnumerateFiles(directory, "agent-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (DateOnly.TryParseExact(name.AsSpan("agent-".Length), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fileDay) && fileDay < day)
            {
                try
                {
                    var size = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += size;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        return freed;
    }

    private void Prune(DateOnly today) => RemoveOlderThan(Directory, today.AddDays(-KeepDays));

    private static string Short(LogLevel level) => level switch
    {
        LogLevel.Trace => "trce",
        LogLevel.Debug => "dbug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "fail",
        LogLevel.Critical => "crit",
        _ => "none",
    };

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private sealed class Logger(AgentLogFile file, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (IsEnabled(logLevel))
            {
                file.Write(logLevel, category, formatter(state, exception), exception);
            }
        }
    }
}
