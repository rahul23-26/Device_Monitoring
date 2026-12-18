using System.Text;
using EdgeAI.Integration;
using EdgeAI.Shared.Agent;

namespace EdgeAI.Application.Devices;

/// <summary>
/// What a device says about its problems is input like any other: names and codes are reduced to a safe alphabet and cut to the
/// column lengths, category and severity must be known words, times may not lie in the future.
/// </summary>
public static class ErrorReportText
{
    public const int ComponentLength = 96;
    public const int CodeLength = 128;
    public const int MessageLength = 512;
    public const int DetailLength = 4000;
    public const int MaxCount = 1_000_000;

    public sealed record Report(string Component, string Code, ErrorCategory Category, ErrorSeverity Severity, string Message, string Detail, DateTimeOffset FirstAt, DateTimeOffset LastAt, int Count, bool Fixed);

    public static Report Clean(AgentErrorReport report, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(report);
        var component = Name(report.Component, ComponentLength, "agent");
        var code = Name(report.Code, CodeLength, "agent.unknown");
        var category = Enum.TryParse<ErrorCategory>(report.Category, true, out var c) && Enum.IsDefined(c) ? c : ErrorCategory.Unknown;
        var severity = Enum.TryParse<ErrorSeverity>(report.Severity, true, out var s) && Enum.IsDefined(s) ? s : ErrorSeverity.Error;
        var message = Text(report.Message);
        if (message.Length == 0)
        {
            message = code;
        }

        var fix = Text(report.Fix);
        if (report.Fixed && fix.Length > 0)
        {
            message = $"{message.TrimEnd('.')}. Fixed automatically: {fix}";
        }

        var detail = (report.Detail ?? string.Empty).Replace("\0", string.Empty, StringComparison.Ordinal);
        if (detail.Length == 0)
        {
            detail = message;
        }

        var last = report.LastAt > now || report.LastAt == default ? now : report.LastAt;
        var first = report.FirstAt > last || report.FirstAt == default ? last : report.FirstAt;
        return new Report(component, code, category, severity, Cut(message, MessageLength), Cut(detail, DetailLength), first, last, Math.Clamp(report.Count, 0, MaxCount), report.Fixed);
    }

    /// <summary>Letters, digits and . _ - only, lower case: the code of a problem and the component it belongs to.</summary>
    private static string Name(string? value, int length, string fallback)
    {
        var text = new StringBuilder(Math.Min(length, value?.Length ?? 0));
        foreach (var ch in value ?? string.Empty)
        {
            if (text.Length == length)
            {
                break;
            }

            text.Append(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' ? char.ToLowerInvariant(ch) : '_');
        }

        var name = text.ToString().Trim('_', '.', '-');
        return name.Length == 0 ? fallback : name;
    }

    /// <summary>One line: control characters become spaces.</summary>
    private static string Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var text = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            text.Append(char.IsControl(ch) ? ' ' : ch);
        }

        return text.ToString().Trim();
    }

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
}
