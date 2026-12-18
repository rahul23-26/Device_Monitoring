using System.Diagnostics;
using System.Globalization;
using EdgeAI.EdgeAgent.Logging;
using Microsoft.Extensions.Configuration;

namespace EdgeAI.EdgeAgent.Background;

/// <summary>
/// How the agent runs on a device without anybody watching it:
/// <list type="bullet">
/// <item><c>--background</c> starts a supervisor without a window and returns at once: the command window may be closed.</item>
/// <item><c>--supervise</c> (the supervisor) runs the agent and starts it again when it stops unexpectedly, waiting longer after each crash in a row.</item>
/// <item><c>--stop</c> asks a running agent and its supervisor to stop (file data/stop.request), and ends them if they do not.</item>
/// <item><c>--status</c> says whether the agent runs, and where its log is.</item>
/// </list>
/// One agent per data folder: a second start finds the lock data/agent.lock held and ends with <see cref="ExitAlreadyRunning"/>.
/// Starting with Windows is the business of the start file (start-agent.cmd), which puts an entry into the Startup folder.
/// </summary>
public static class AgentProcess
{
    public const int ExitStopped = 0;
    public const int ExitFailed = 1;
    public const int ExitCannotStart = 2;
    public const int ExitAlreadyRunning = 3;

    public const string Background = "--background";
    public const string Supervise = "--supervise";
    public const string Stop = "--stop";
    public const string Status = "--status";
    public const string Quiet = "--quiet";

    /// <summary>Waits after an unexpected stop, one more step for each crash in a row (seconds).</summary>
    public static readonly int[] RestartDelays = [10, 30, 60, 120, 300];
    /// <summary>An agent that ran this long counts as having started well: the next crash waits the shortest time again.</summary>
    public static readonly TimeSpan StableRun = TimeSpan.FromMinutes(10);

    private static readonly string[] Verbs = [Background, Supervise, Stop, Status, Quiet];

    public static string StopFile(string dataDirectory) => Path.Combine(dataDirectory, "stop.request");
    public static string AgentLock(string dataDirectory) => Path.Combine(dataDirectory, "agent.lock");
    public static string SupervisorLock(string dataDirectory) => Path.Combine(dataDirectory, "supervisor.lock");
    public static string SupervisorLog(string dataDirectory) => Path.Combine(dataDirectory, "logs", "supervisor.log");

    public static bool IsCommand(IReadOnlyList<string> args) => args.Any(a => a is Background or Supervise or Stop or Status);

    /// <summary>The arguments for the host: without the words above, which the configuration would not understand.</summary>
    public static string[] HostArguments(IReadOnlyList<string> args) => [.. args.Where(a => !Verbs.Contains(a, StringComparer.Ordinal))];

    /// <summary>The settings as the host will read them (agent.json, /etc/edgeai/agent.json, EDGEAGENT_* variables), before the host exists.</summary>
    public static IConfiguration ReadSettings(IReadOnlyList<string> args) => new ConfigurationBuilder()
        .SetBasePath(Directory.GetCurrentDirectory())
        .AddJsonFile("agent.json", optional: true, reloadOnChange: false)
        .AddJsonFile("/etc/edgeai/agent.json", optional: true, reloadOnChange: false)
        .AddEnvironmentVariables("EDGEAGENT_")
        .AddCommandLine([.. HostArguments(args)])
        .Build();

    public static string DataDirectory(IConfiguration settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var value = settings["Agent:DataDirectory"];
        return Path.GetFullPath(string.IsNullOrWhiteSpace(value) ? new Configuration.AgentOptions().DataDirectory : value);
    }

    public static async Task<int> RunCommandAsync(IReadOnlyList<string> args, string dataDirectory, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args.Contains(Supervise))
        {
            Directory.CreateDirectory(dataDirectory);
            return await SuperviseAsync(dataDirectory, HostArguments(args));
        }

        if (args.Contains(Background))
        {
            Directory.CreateDirectory(dataDirectory);
            return await StartInBackgroundAsync(dataDirectory, HostArguments(args), args.Contains(Quiet) ? null : output);
        }

        // Only looking, or asking to stop: nothing is created where no agent ever ran.
        if (args.Contains(Stop))
        {
            return await StopAsync(dataDirectory, output);
        }

        return ShowStatus(dataDirectory, output);
    }

    // ------------------------------------------------------------------ --background

    /// <param name="output">Null with --quiet (start with Windows): no window to write to, and no reason to wait.</param>
    private static async Task<int> StartInBackgroundAsync(string dataDirectory, string[] arguments, TextWriter? output)
    {
        if (InstanceLock.IsHeld(SupervisorLock(dataDirectory)))
        {
            output?.WriteLine($"The EdgeAI agent already runs in the background (supervisor process {InstanceLock.Pid(SupervisorLock(dataDirectory))?.ToString(CultureInfo.InvariantCulture) ?? "?"}).");
            return ExitStopped;
        }

        if (InstanceLock.IsHeld(AgentLock(dataDirectory)))
        {
            output?.WriteLine($"An EdgeAI agent already runs for {dataDirectory} (process {InstanceLock.Pid(AgentLock(dataDirectory))?.ToString(CultureInfo.InvariantCulture) ?? "?"}), in a window or as a service.");
            output?.WriteLine("Stop it first (close its window, or start-agent.cmd /stop), then start again.");
            return ExitAlreadyRunning;
        }

        TryDelete(StopFile(dataDirectory));
        using var supervisor = Process.Start(Start(Supervise, arguments)) ?? throw new InvalidOperationException("The supervisor did not start.");
        if (output is null)
        {
            return ExitStopped;
        }

        // Wait until the agent holds its lock: then it really runs. A supervisor that ends at once had a reason; the log says it.
        for (var waited = 0; waited < 15; waited++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            if (supervisor.HasExited)
            {
                output?.WriteLine($"The supervisor stopped at once (exit code {supervisor.ExitCode.ToString(CultureInfo.InvariantCulture)}). Log: {SupervisorLog(dataDirectory)}");
                return ExitFailed;
            }

            if (InstanceLock.IsHeld(AgentLock(dataDirectory)))
            {
                output?.WriteLine($"The EdgeAI agent runs in the background now (supervisor process {supervisor.Id.ToString(CultureInfo.InvariantCulture)}).");
                output?.WriteLine($"Its log: {AgentLogFile.LogDirectory(dataDirectory)}");
                return ExitStopped;
            }
        }

        output.WriteLine($"The supervisor runs (process {supervisor.Id.ToString(CultureInfo.InvariantCulture)}), the agent has not started yet. Look into {AgentLogFile.LogDirectory(dataDirectory)}.");
        return ExitStopped;
    }

    /// <summary>The same program again, without a window: CREATE_NO_WINDOW on Windows. It does not end with the window it was started from.</summary>
    private static ProcessStartInfo Start(string? verb, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("The path of the agent is not known."))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        if (verb is not null)
        {
            start.ArgumentList.Add(verb);
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    // ------------------------------------------------------------------ --supervise

    private static async Task<int> SuperviseAsync(string dataDirectory, string[] arguments)
    {
        using var held = InstanceLock.TryTake(SupervisorLock(dataDirectory));
        if (held is null)
        {
            return ExitStopped; // another supervisor looks after this folder
        }

        var log = SupervisorLog(dataDirectory);
        Note(log, $"supervisor started (process {Environment.ProcessId.ToString(CultureInfo.InvariantCulture)})");
        var crashesInRow = 0;
        while (!File.Exists(StopFile(dataDirectory)))
        {
            var started = DateTimeOffset.UtcNow;
            Process agent;
            try
            {
                var start = Start(null, arguments);
                start.Environment["EDGEAGENT_SUPERVISED"] = "1";
                agent = Process.Start(start) ?? throw new InvalidOperationException("Process.Start returned nothing.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            {
                Note(log, $"the agent could not be started: {ex.Message}; next attempt in 60 s");
                if (await WaitOrStopAsync(dataDirectory, 60))
                {
                    break;
                }

                continue;
            }

            Note(log, $"agent started (process {agent.Id.ToString(CultureInfo.InvariantCulture)})");
            await agent.WaitForExitAsync();
            var code = agent.ExitCode;
            agent.Dispose();
            if (File.Exists(StopFile(dataDirectory)))
            {
                Note(log, "agent stopped on request");
                break;
            }

            if (code == ExitStopped)
            {
                Note(log, "agent ended normally (exit code 0)");
                break;
            }

            if (code == ExitAlreadyRunning)
            {
                Note(log, "another agent runs for this folder; the supervisor ends");
                break;
            }

            var stopped = DateTimeOffset.UtcNow;
            if (stopped - started >= StableRun)
            {
                crashesInRow = 0;
            }

            var delay = code == ExitCannotStart ? RestartDelays[^1] : RestartDelays[Math.Min(crashesInRow, RestartDelays.Length - 1)];
            crashesInRow++;
            var earlier = SafeRead(dataDirectory);
            var report = new CrashReport(code, stopped, delay, (earlier?.Restarts ?? 0) + 1, AgentLogFile.Tail(AgentLogFile.LogDirectory(dataDirectory), 40, DateOnly.FromDateTime(DateTime.Now)));
            try
            {
                report.Write(dataDirectory);
            }
            catch (IOException ex)
            {
                Note(log, $"crash report not written: {ex.Message}");
            }

            Note(log, $"agent stopped unexpectedly (exit code {report.ExitCodeText}: {report.ExitMeaning}); starting it again in {delay.ToString(CultureInfo.InvariantCulture)} s");
            if (await WaitOrStopAsync(dataDirectory, delay))
            {
                Note(log, "stop requested while waiting");
                break;
            }
        }

        Note(log, "supervisor ended");
        return ExitStopped;
    }

    private static CrashReport? SafeRead(string dataDirectory)
    {
        try
        {
            return CrashReport.Read(dataDirectory);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Waits the given seconds; true when a stop was requested meanwhile.</summary>
    private static async Task<bool> WaitOrStopAsync(string dataDirectory, int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            if (File.Exists(StopFile(dataDirectory)))
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        return File.Exists(StopFile(dataDirectory));
    }

    private static void Note(string log, string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            if (File.Exists(log) && new FileInfo(log).Length > 1024 * 1024)
            {
                File.Move(log, log + ".old", overwrite: true);
            }

            File.AppendAllText(log, string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ} {line}{Environment.NewLine}"));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------ --stop and --status

    private static async Task<int> StopAsync(string dataDirectory, TextWriter output)
    {
        var agentLock = AgentLock(dataDirectory);
        var supervisorLock = SupervisorLock(dataDirectory);
        if (!InstanceLock.IsHeld(agentLock) && !InstanceLock.IsHeld(supervisorLock))
        {
            output.WriteLine("The EdgeAI agent is not running.");
            TryDelete(StopFile(dataDirectory));
            return ExitStopped;
        }

        output.WriteLine("Asking the EdgeAI agent to stop ...");
        await File.WriteAllTextAsync(StopFile(dataDirectory), DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        for (var waited = 0; waited < 30 && (InstanceLock.IsHeld(agentLock) || InstanceLock.IsHeld(supervisorLock)); waited++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        foreach (var held in new[] { supervisorLock, agentLock }.Where(InstanceLock.IsHeld))
        {
            // It did not stop by itself within 30 seconds.
            if (InstanceLock.Pid(held) is { } pid)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                    output.WriteLine($"Process {pid.ToString(CultureInfo.InvariantCulture)} did not stop by itself and was ended.");
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    output.WriteLine($"Process {pid.ToString(CultureInfo.InvariantCulture)} could not be ended: {ex.Message}");
                }
            }
        }

        TryDelete(StopFile(dataDirectory));
        var stopped = !InstanceLock.IsHeld(agentLock) && !InstanceLock.IsHeld(supervisorLock);
        output.WriteLine(stopped ? "The EdgeAI agent has stopped." : "The EdgeAI agent is still running.");
        return stopped ? ExitStopped : ExitFailed;
    }

    private static int ShowStatus(string dataDirectory, TextWriter output)
    {
        var agent = InstanceLock.IsHeld(AgentLock(dataDirectory)) ? InstanceLock.Pid(AgentLock(dataDirectory)) ?? -1 : (int?)null;
        var supervisor = InstanceLock.IsHeld(SupervisorLock(dataDirectory)) ? InstanceLock.Pid(SupervisorLock(dataDirectory)) ?? -1 : (int?)null;
        output.WriteLine((agent, supervisor) switch
        {
            ({ } a, { } s) => $"The EdgeAI agent runs in the background: agent process {a.ToString(CultureInfo.InvariantCulture)}, supervisor process {s.ToString(CultureInfo.InvariantCulture)}.",
            ({ } a, null) => $"The EdgeAI agent runs (process {a.ToString(CultureInfo.InvariantCulture)}) without a supervisor, probably in a window.",
            (null, { } s) => $"The supervisor runs (process {s.ToString(CultureInfo.InvariantCulture)}) and waits to start the agent again; see {SupervisorLog(dataDirectory)}.",
            _ => "The EdgeAI agent is not running.",
        });
        output.WriteLine($"Data folder: {dataDirectory}");
        output.WriteLine($"Log: {AgentLogFile.LogDirectory(dataDirectory)}");
        var tail = AgentLogFile.Tail(AgentLogFile.LogDirectory(dataDirectory), 8, DateOnly.FromDateTime(DateTime.Now));
        if (tail.Length > 0)
        {
            output.WriteLine("Last lines of the log:");
            output.WriteLine(tail);
        }

        return agent is null ? ExitFailed : ExitStopped;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// An exclusive lock on a file, held for the life of the process and given up by the operating system when the process ends,
/// however it ends. The process id is written next to it (name.pid) for <c>--stop</c> and <c>--status</c>.
/// </summary>
public sealed class InstanceLock : IDisposable
{
    private readonly FileStream _stream;
    private readonly string _pidFile;

    private InstanceLock(FileStream stream, string pidFile)
    {
        _stream = stream;
        _pidFile = pidFile;
    }

    /// <summary>Takes the lock for this process. Tries a few times: a <see cref="IsHeld"/> of another process holds it for a moment.</summary>
    public static InstanceLock? TryTake(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        FileStream? stream = null;
        for (var attempt = 0; attempt < 5 && stream is null; attempt++)
        {
            if (attempt > 0)
            {
                Thread.Sleep(100);
            }

            stream = Open(path);
        }

        if (stream is null)
        {
            return null;
        }

        var pidFile = path + ".pid";
        try
        {
            File.WriteAllText(pidFile, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        }
        catch (IOException)
        {
        }

        return new InstanceLock(stream, pidFile);
    }

    /// <summary>True while a process holds the lock. Looks without taking it for longer than the look.</summary>
    public static bool IsHeld(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        using var probe = Open(path);
        return probe is null;
    }

    private static FileStream? Open(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static int? Pid(string path)
    {
        try
        {
            return int.TryParse(File.ReadAllText(path + ".pid").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) ? pid : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose() => _stream.Dispose();
}
