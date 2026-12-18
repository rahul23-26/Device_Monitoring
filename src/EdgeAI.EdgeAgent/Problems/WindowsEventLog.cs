using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using EdgeAI.EdgeAgent.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Problems;

/// <summary>One error or critical entry of a Windows event log.</summary>
public sealed record WindowsEvent(string Log, string Provider, int EventId, int Level, long RecordId, DateTimeOffset At, string Message);

/// <summary>
/// The errors Windows itself records on this device (event logs System and Application, levels Critical and Error): unexpected
/// shutdowns, services that stopped, failing disks and drivers, crashing programs. Read with wevtutil, which every Windows has and
/// which needs no administrator for these two logs. Each kind of event (log, source, event id) is one error on the platform, its
/// repeats counted. The position reached is kept in data/eventlog.position, so a restart neither repeats nor skips entries.
/// </summary>
public sealed class WindowsEventLog(IOptions<AgentOptions> options, ProblemJournal journal, ILogger<WindowsEventLog> logger)
{
    public static readonly string[] Logs = ["System", "Application"];
    public const int MaxPerRead = 50;
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);
    /// <summary>The first look of a new agent goes this far back.</summary>
    public static readonly TimeSpan FirstLook = TimeSpan.FromHours(24);

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    /// <summary>Lines other .NET programs log into the Application log (".NET Runtime" 1000): their business, not a fault of the device.</summary>
    private static bool Ignored(WindowsEvent e) => e.Provider == ".NET Runtime" && e.EventId == 1000;

    private string PositionFile => Path.Combine(options.Value.DataDirectory, "eventlog.position");

    public async Task RunAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !options.Value.ReportWindowsEventLog)
        {
            return;
        }

        var positions = ReadPositions();
        while (!ct.IsCancellationRequested)
        {
            foreach (var log in Logs)
            {
                try
                {
                    var after = positions.GetValueOrDefault(log);
                    var events = await QueryAsync(log, after, ct);
                    foreach (var e in events.Where(e => !Ignored(e)).OrderBy(e => e.RecordId))
                    {
                        Report(e);
                    }

                    if (events.Count > 0)
                    {
                        positions[log] = events.Max(e => e.RecordId);
                    }
                    else if (after == 0)
                    {
                        // Nothing in the first look: start after the newest entry, whatever its level.
                        positions[log] = await NewestRecordAsync(log, ct);
                    }
                    else if (await NewestRecordAsync(log, ct) is var newest && newest < after)
                    {
                        // Somebody cleared the log: its numbers start again from 1.
                        positions[log] = newest;
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or XmlException or System.ComponentModel.Win32Exception)
                {
                    logger.LogWarning("Windows event log {Log} could not be read: {Error}", log, ex.Message);
                }
            }

            WritePositions(positions);
            await Task.Delay(Interval, ct);
        }
    }

    private void Report(WindowsEvent e)
    {
        var line = FirstLine(e.Message);
        var message = $"Windows {e.Log} log, {e.Provider} {e.EventId.ToString(CultureInfo.InvariantCulture)}: {line}";
        var detail = string.Create(CultureInfo.InvariantCulture, $"{e.At:yyyy-MM-dd HH:mm:ss}Z  {e.Log}  {e.Provider}  event {e.EventId}  record {e.RecordId}\n{e.Message}");
        // Critical entries (an unexpected restart, a failing disk) count as errors of the device; "Error" entries of Windows are
        // frequent and often harmless, so they are warnings here and do not raise an alert each.
        journal.Report($"windows.{e.Log}", $"windows.{e.Log}.{e.Provider}.{e.EventId.ToString(CultureInfo.InvariantCulture)}", ProblemCategory.Device,
            e.Level == 1 ? ProblemSeverity.Error : ProblemSeverity.Warning, message, detail, e.At);
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        return line.Length > 400 ? line[..400] : line;
    }

    /// <summary>Errors and critical entries after <paramref name="afterRecord"/>; with 0, those of the last day. At most <see cref="MaxPerRead"/>, newest first.</summary>
    public static async Task<IReadOnlyList<WindowsEvent>> QueryAsync(string log, long afterRecord, CancellationToken ct)
    {
        var filter = afterRecord > 0
            ? string.Create(CultureInfo.InvariantCulture, $"*[System[(Level=1 or Level=2) and EventRecordID > {afterRecord}]]")
            : string.Create(CultureInfo.InvariantCulture, $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {(long)FirstLook.TotalMilliseconds}]]]");
        var xml = await RunAsync(["qe", log, $"/q:{filter}", string.Create(CultureInfo.InvariantCulture, $"/c:{MaxPerRead}"), "/rd:true", "/f:RenderedXml"], ct);
        return Parse(log, xml);
    }

    public static async Task<long> NewestRecordAsync(string log, CancellationToken ct)
    {
        var xml = await RunAsync(["qe", log, "/c:1", "/rd:true", "/f:xml"], ct);
        return Parse(log, xml).Select(e => e.RecordId).DefaultIfEmpty(0).Max();
    }

    /// <summary>wevtutil writes the events one after another without a root element.</summary>
    public static IReadOnlyList<WindowsEvent> Parse(string log, string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return [];
        }

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, ConformanceLevel = ConformanceLevel.Fragment };
        var events = new List<WindowsEvent>();
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        reader.MoveToContent();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Event")
            {
                var element = (XElement)XNode.ReadFrom(reader);
                var system = element.Element(Ns + "System");
                if (system is null)
                {
                    continue;
                }

                var provider = (string?)system.Element(Ns + "Provider")?.Attribute("Name") ?? "unknown";
                _ = int.TryParse((string?)system.Element(Ns + "EventID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id);
                _ = int.TryParse((string?)system.Element(Ns + "Level"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var level);
                _ = long.TryParse((string?)system.Element(Ns + "EventRecordID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var record);
                var at = DateTimeOffset.TryParse((string?)system.Element(Ns + "TimeCreated")?.Attribute("SystemTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : DateTimeOffset.UtcNow;
                var message = (string?)element.Element(Ns + "RenderingInfo")?.Element(Ns + "Message");
                if (string.IsNullOrWhiteSpace(message))
                {
                    // No text for this event on this machine: its data fields are the next best thing.
                    message = string.Join("; ", (element.Element(Ns + "EventData")?.Elements(Ns + "Data") ?? []).Select(d => d.Value).Where(v => v.Length > 0));
                }

                events.Add(new WindowsEvent(log, provider, id, level, record, at, message.Replace("\r", string.Empty, StringComparison.Ordinal).Trim()));
            }
            else
            {
                reader.Read();
            }
        }

        return events;
    }

    private static async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo("wevtutil.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("wevtutil did not start.");
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            process.Kill();
            throw new IOException("wevtutil did not answer within 30 seconds.");
        }

        if (process.ExitCode != 0)
        {
            throw new IOException($"wevtutil ended with {process.ExitCode}: {(await error).Trim()}");
        }

        return await output;
    }

    private Dictionary<string, long> ReadPositions()
    {
        var positions = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(PositionFile))
            {
                foreach (var line in File.ReadAllLines(PositionFile))
                {
                    var parts = line.Split('=', 2);
                    if (parts.Length == 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    {
                        positions[parts[0].Trim()] = value;
                    }
                }
            }
        }
        catch (IOException ex)
        {
            logger.LogDebug("Event log position not read: {Error}", ex.Message);
        }

        return positions;
    }

    private void WritePositions(Dictionary<string, long> positions)
    {
        try
        {
            Directory.CreateDirectory(options.Value.DataDirectory);
            File.WriteAllLines(PositionFile, positions.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Key}={p.Value}")));
        }
        catch (IOException ex)
        {
            logger.LogDebug("Event log position not kept: {Error}", ex.Message);
        }
    }
}
