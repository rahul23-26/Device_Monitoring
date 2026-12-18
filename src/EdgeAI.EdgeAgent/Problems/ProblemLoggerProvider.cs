using System.Globalization;
using System.Net.Http;
using System.Security.Authentication;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Problems;

/// <summary>
/// Every error and critical line the agent logs becomes a problem report: the platform then shows the device's failures without
/// anyone reading its log. The code is stable per message template, so the same failure is counted on one error.
/// </summary>
public sealed class ProblemLoggerProvider(ProblemJournal journal) : ILoggerProvider
{
    /// <summary>Lines of the sender itself are not reported: a failing upload would report itself without end.</summary>
    private const string OwnCategory = "EdgeAI.EdgeAgent.Problems";

    public ILogger CreateLogger(string categoryName) => new Logger(journal, categoryName);

    public void Dispose()
    {
    }

    internal static string ShortName(string category)
    {
        var dot = category.LastIndexOf('.');
        return (dot >= 0 ? category[(dot + 1)..] : category).ToLowerInvariant();
    }

    /// <summary>FNV-1a of the message template: the same on every device and every start, unlike string.GetHashCode.</summary>
    internal static string Fingerprint(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text)
        {
            hash = (hash ^ ch) * 16777619u;
        }

        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    internal static string CategoryOf(string loggerCategory, Exception? exception) => exception switch
    {
        AuthenticationException => ProblemCategory.Authentication,
        TimeoutException or TaskCanceledException => ProblemCategory.Timeout,
        HttpRequestException or IOException when loggerCategory.Contains(".Commands", StringComparison.Ordinal) || loggerCategory.Contains(".Platform", StringComparison.Ordinal) || loggerCategory.Contains(".Telemetry", StringComparison.Ordinal) => ProblemCategory.Connection,
        _ when loggerCategory.Contains(".Deployment", StringComparison.Ordinal) => ProblemCategory.Deployment,
        _ when loggerCategory.Contains(".Sensors", StringComparison.Ordinal) || loggerCategory == "Sensors" => ProblemCategory.DataQuality,
        _ when loggerCategory.Contains(".Commands", StringComparison.Ordinal) || loggerCategory.Contains(".Platform", StringComparison.Ordinal) => ProblemCategory.Connection,
        _ => ProblemCategory.Runtime,
    };

    private sealed class Logger(ProblemJournal journal, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error && logLevel != LogLevel.None && !category.StartsWith(OwnCategory, StringComparison.Ordinal);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            var template = state is IReadOnlyList<KeyValuePair<string, object?>> values
                ? values.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value as string ?? message
                : message;
            var name = ShortName(category);
            var code = $"agent.{name}.{(string.IsNullOrEmpty(eventId.Name) ? Fingerprint(template) : eventId.Name)}";
            var detail = exception is null ? message : $"{message}\n{exception}";
            journal.Report($"agent.{name}", code, CategoryOf(category, exception), logLevel == LogLevel.Critical ? ProblemSeverity.Critical : ProblemSeverity.Error, message, detail);
        }
    }
}
