using System.Globalization;
using System.Text;

namespace EdgeAI.EdgeAgent.Background;

/// <summary>
/// What the supervisor leaves for the agent it starts again after an unexpected stop: when it stopped, with which exit code, how
/// long the supervisor waited, and the last lines of the log. The new agent reports it to the platform and deletes the file.
/// Several restarts before the agent got to report are counted in one file.
/// </summary>
public sealed record CrashReport(int ExitCode, DateTimeOffset StoppedAt, int RestartAfterSeconds, int Restarts, string LastLines)
{
    public const string FileName = "last-crash.txt";
    private const string Separator = "---";

    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, "logs", FileName);

    /// <summary>The exit code in words, for the codes Windows and .NET use when a program dies.</summary>
    public string ExitMeaning => unchecked((uint)ExitCode) switch
    {
        1 => "a part of the agent failed and it stopped itself, or it was ended from outside",
        2 => "the agent could not start",
        0xE0434352 => "an unhandled .NET exception",
        0xC0000005 => "an access violation",
        0xC00000FD => "a stack overflow",
        0xC0000409 => "a fatal error in the runtime",
        0xC000013A => "it was closed with Ctrl+C or the window was closed",
        0xC0000017 or 0xC000012D => "the device ran out of memory",
        _ => "an unknown reason",
    };

    public string ExitCodeText => ExitCode is >= 0 and < 256
        ? ExitCode.ToString(CultureInfo.InvariantCulture)
        : string.Create(CultureInfo.InvariantCulture, $"0x{unchecked((uint)ExitCode):X8}");

    public void Write(string dataDirectory)
    {
        var path = PathIn(dataDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"exitCode={ExitCode}\n")
            .Append(CultureInfo.InvariantCulture, $"stoppedAt={StoppedAt.UtcDateTime:O}\n")
            .Append(CultureInfo.InvariantCulture, $"restartAfterSeconds={RestartAfterSeconds}\n")
            .Append(CultureInfo.InvariantCulture, $"restarts={Restarts}\n")
            .Append(Separator).Append('\n')
            .Append(LastLines);
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }

    public static CrashReport? Read(string dataDirectory)
    {
        var path = PathIn(dataDirectory);
        if (!File.Exists(path))
        {
            return null;
        }

        var text = File.ReadAllText(path);
        var split = text.IndexOf("\n" + Separator + "\n", StringComparison.Ordinal);
        var head = split >= 0 ? text[..split] : text;
        var lines = split >= 0 ? text[(split + Separator.Length + 2)..] : string.Empty;
        var values = head.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.Ordinal);
        int Int(string key) => values.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var at = values.TryGetValue("stoppedAt", out var s) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : File.GetLastWriteTimeUtc(path);
        return new CrashReport(Int("exitCode"), at, Int("restartAfterSeconds"), Math.Max(1, Int("restarts")), lines);
    }

    public static void Delete(string dataDirectory)
    {
        try
        {
            File.Delete(PathIn(dataDirectory));
        }
        catch (IOException)
        {
        }
    }
}
