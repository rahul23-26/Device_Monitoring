using System.Diagnostics;
using System.Globalization;
using System.Text;
using EdgeAI.EdgeAgent.Background;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Logging;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Problems;

/// <summary>
/// Repairs the agent makes by itself, each reported to the platform with what it did:
/// <list type="bullet">
/// <item>after a crash the supervisor starts the agent again; the agent reports the crash with the last lines of its log;</item>
/// <item>a damaged buffer file is set aside and replaced (see <see cref="SqliteBuffer"/>);</item>
/// <item>when the disk is almost full the agent removes its own old files: logs, superseded models, abandoned downloads, damaged buffers;</item>
/// <item>when the device is overloaded the agent lowers its own priority and gives memory back, and names the programs using the most;</item>
/// <item>when the platform does not answer, the agent opens a new connection and keeps its readings until it is back.</item>
/// </list>
/// The agent never touches what is not its own: other programs, user files, Windows settings.
/// </summary>
public sealed class SelfHealer(IOptions<AgentOptions> options, ProblemJournal journal, ModelStore models, SqliteBuffer buffer, PlatformApiClient api, TimeProvider clock, ILogger<SelfHealer> logger)
{
    public const string DiskComponent = "device.disk";
    public const string DiskLow = "device.disk_low";
    public const string LoadComponent = "device.resources";
    public const string Overloaded = "device.overloaded";
    public const string SupervisorComponent = "agent.supervisor";
    public const string Crashed = "agent.crashed";
    public const string BufferComponent = "agent.buffer";
    public const string BufferDamaged = "agent.buffer_damaged";
    public const string ConnectionComponent = "agent.connection";
    public const string Unreachable = "agent.platform_unreachable";

    public static readonly TimeSpan DiskInterval = TimeSpan.FromMinutes(5);
    /// <summary>The clean-up runs at most this often, and an unsolved full disk is reported again this often.</summary>
    public static readonly TimeSpan DiskRepeat = TimeSpan.FromHours(1);
    /// <summary>A platform that stays away shorter than this is normal (a restart, a short network gap) and not reported.</summary>
    public static readonly TimeSpan UnreachableReported = TimeSpan.FromMinutes(3);
    public const int FailuresBeforeNewConnection = 3;

    private readonly AgentOptions _options = options.Value;
    private readonly object _lock = new();
    private DateTimeOffset _lastCleanUp = DateTimeOffset.MinValue;
    private DateTimeOffset _lastDiskReport = DateTimeOffset.MinValue;
    private DateTimeOffset? _overSince;
    private DateTimeOffset? _normalSince;
    private bool _steppedBack;
    private DateTimeOffset? _downSince;
    private int _failures;
    private string? _lastFailure;
    private bool _newConnection;

    public bool SteppedBack => _steppedBack;

    /// <summary>At start: what happened while the agent was not running (a crash, a damaged buffer).</summary>
    public void ReportStart()
    {
        if (CrashReport.Read(_options.DataDirectory) is { } crash)
        {
            journal.Fixed(SupervisorComponent, Crashed, ProblemCategory.Runtime, ProblemSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"The agent stopped unexpectedly at {crash.StoppedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC (exit code {crash.ExitCodeText}: {crash.ExitMeaning})."),
                crash.Restarts > 1
                    ? string.Create(CultureInfo.InvariantCulture, $"the supervisor started it again ({crash.Restarts} times, the last time after {crash.RestartAfterSeconds} s)")
                    : string.Create(CultureInfo.InvariantCulture, $"the supervisor started it again after {crash.RestartAfterSeconds} s"),
                string.IsNullOrWhiteSpace(crash.LastLines) ? null : "Last lines of the log before the stop:\n" + crash.LastLines, crash.Restarts, crash.StoppedAt);
            CrashReport.Delete(_options.DataDirectory);
            logger.LogWarning("The agent had stopped unexpectedly at {At} (exit code {Code}); the supervisor started it again", crash.StoppedAt, crash.ExitCodeText);
        }

        if (buffer.Recovery is { } recovery)
        {
            journal.Fixed(BufferComponent, BufferDamaged, ProblemCategory.Runtime, ProblemSeverity.Warning,
                "The local buffer file of the agent was damaged and could not be read.",
                $"it was moved aside as {Path.GetFileName(recovery.SetAsidePath)} and a new, empty buffer was made; readings that had not been sent from the old file are lost",
                recovery.Reason);
            logger.LogWarning("The buffer file was damaged ({Reason}); set aside as {File}", recovery.Reason, recovery.SetAsidePath);
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            CheckDisk();
            await Task.Delay(DiskInterval, ct);
        }
    }

    // ------------------------------------------------------------------ disk

    public void CheckDisk()
    {
        var before = Disk();
        if (before is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var drive = before.Value.Drive;
        if (!IsLow(before.Value))
        {
            journal.Clear(DiskComponent, DiskLow, ProblemCategory.Device, ProblemSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"Disk {drive} was almost full."),
                string.Create(CultureInfo.InvariantCulture, $"there is enough free space again ({Describe(before.Value)})"));
            return;
        }

        var freed = 0L;
        var done = new List<string>();
        if (_options.SelfHealing && now - _lastCleanUp >= DiskRepeat)
        {
            _lastCleanUp = now;
            (freed, done) = CleanUp();
            logger.LogWarning("Disk {Drive} almost full ({Free}); the agent removed {Mb} MB of its own files: {Done}", drive, Describe(before.Value), freed / 1048576, string.Join("; ", done));
        }

        var after = Disk() ?? before.Value;
        var detail = DiskDetail(done);
        if (!IsLow(after))
        {
            _lastDiskReport = DateTimeOffset.MinValue;
            journal.Fixed(DiskComponent, DiskLow, ProblemCategory.Device, ProblemSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"Disk {drive} was almost full ({Describe(before.Value)})."),
                string.Create(CultureInfo.InvariantCulture, $"the agent removed {freed / 1048576.0:0.#} MB of its own old files ({string.Join(", ", done)}); now {Describe(after)}"), detail);
            return;
        }

        if (now - _lastDiskReport < DiskRepeat && journal.IsOpen(DiskComponent, DiskLow))
        {
            return;
        }

        _lastDiskReport = now;
        var severe = after.FreePercent < 2 || after.FreeMb < 500;
        var message = new StringBuilder().Append(CultureInfo.InvariantCulture, $"Disk {drive} is almost full: {Describe(after)}.");
        message.Append(freed > 0
            ? string.Create(CultureInfo.InvariantCulture, $" The agent removed {freed / 1048576.0:0.#} MB of its own files; that is not enough, space must be freed on the device.")
            : " The agent's own files are already small; space must be freed on the device.");
        journal.Report(DiskComponent, DiskLow, ProblemCategory.Device, severe ? ProblemSeverity.Error : ProblemSeverity.Warning, message.ToString(), detail);
    }

    private readonly record struct DiskState(string Drive, long TotalMb, long FreeMb)
    {
        public double FreePercent => TotalMb > 0 ? 100.0 * FreeMb / TotalMb : 100;
    }

    private bool IsLow(DiskState disk) => disk.FreePercent < _options.DiskLowPercent || disk.FreeMb < _options.DiskLowMb;

    private static string Describe(DiskState disk) => string.Create(CultureInfo.InvariantCulture, $"{disk.FreePercent:0.0}% free, {disk.FreeMb / 1024.0:0.0} GB of {disk.TotalMb / 1024.0:0} GB");

    private DiskState? Disk()
    {
        var (total, used) = ResourceSampler.ReadDiskMb(_options.DataDirectory);
        if (total <= 0)
        {
            return null;
        }

        var root = Path.GetPathRoot(Path.GetFullPath(_options.DataDirectory)) ?? "/";
        return new DiskState(root.TrimEnd('\\'), total, total - used);
    }

    /// <summary>What uses the space of the agent, for the operator who has to free more.</summary>
    private string DiskDetail(List<string> done)
    {
        var text = new StringBuilder();
        if (done.Count > 0)
        {
            text.Append("Removed by the agent: ").Append(string.Join("; ", done)).Append('\n');
        }

        text.Append(CultureInfo.InvariantCulture, $"Data folder of the agent: {_options.DataDirectory} ({FolderMb(_options.DataDirectory)} MB)\n");
        if (!string.IsNullOrWhiteSpace(_options.SampleLogFile) && File.Exists(_options.SampleLogFile))
        {
            text.Append(CultureInfo.InvariantCulture, $"Recorded samples (training data, kept): {_options.SampleLogFile} ({new FileInfo(_options.SampleLogFile).Length / 1048576} MB)\n");
        }

        return text.ToString();
    }

    /// <summary>Removes the agent's own files that it does not need. Returns the bytes freed and what was done.</summary>
    internal (long Freed, List<string> Done) CleanUp()
    {
        var done = new List<string>();
        long total = 0;
        void Note(long bytes, string what)
        {
            if (bytes > 0)
            {
                total += bytes;
                done.Add(string.Create(CultureInfo.InvariantCulture, $"{what} ({bytes / 1048576.0:0.#} MB)"));
            }
        }

        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        Note(AgentLogFile.RemoveOlderThan(_options.LogDirectory, today.AddDays(-2)), "log files older than two days");

        var modelsBefore = FolderBytes(models.Root);
        try
        {
            var removed = models.Prune();
            Note(modelsBefore - FolderBytes(models.Root), $"{removed} model version(s) that are neither current nor previous");
        }
        catch (IOException ex)
        {
            logger.LogDebug("Old models not removed: {Error}", ex.Message);
        }

        // Downloads still in progress are hours old at most; older pieces belong to a rollout that has ended.
        Note(DeleteFiles(_options.DownloadsDirectory, "*", f => clock.GetUtcNow() - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(1)), "abandoned downloads");
        Note(DeleteFiles(_options.DataDirectory, Path.GetFileName(_options.BufferFile) + SqliteBuffer.DamagedMarker + "*", _ => true), "damaged buffer files set aside earlier");

        var bufferBefore = FolderBytes(_options.DataDirectory, Path.GetFileName(_options.BufferFile) + "*");
        try
        {
            buffer.Compact();
            Note(bufferBefore - FolderBytes(_options.DataDirectory, Path.GetFileName(_options.BufferFile) + "*"), "space of sent readings in the buffer");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogDebug("Buffer not compacted: {Error}", ex.Message);
        }

        if (done.Count == 0)
        {
            done.Add("nothing of its own was left to remove");
        }

        return (total, done);
    }

    private static long DeleteFiles(string directory, string pattern, Func<string, bool> when)
    {
        long freed = 0;
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        foreach (var file in Directory.EnumerateFiles(directory, pattern))
        {
            try
            {
                if (when(file))
                {
                    var size = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += size;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return freed;
    }

    private static long FolderBytes(string directory, string pattern = "*")
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, pattern, pattern == "*" ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Sum(f => new FileInfo(f).Length)
                : 0;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long FolderMb(string directory) => FolderBytes(directory) / 1048576;

    // ------------------------------------------------------------------ load

    /// <summary>Called with every resource sample. Steps back after <see cref="AgentOptions.OverloadMinutes"/> of overload, and forward after as long a calm.</summary>
    public async Task ObserveAsync(DeviceSample sample, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sample);
        var memory = sample.MemoryTotalMb > 0 ? 100.0 * sample.MemoryUsedMb / sample.MemoryTotalMb : 0;
        var cpu = (double)sample.CpuPercent;
        var limit = _options.OverloadPercent;
        var span = TimeSpan.FromMinutes(Math.Max(0, _options.OverloadMinutes));
        var now = sample.CollectedAt;
        if (cpu >= limit || memory >= limit)
        {
            _normalSince = null;
            _overSince ??= now;
            if (!_steppedBack && now - _overSince.Value >= span)
            {
                await StepBackAsync(cpu, memory, now - _overSince.Value, ct);
            }
        }
        else if (cpu < limit - 10 && memory < limit - 10)
        {
            _overSince = null;
            _normalSince ??= now;
            if (_steppedBack && now - _normalSince.Value >= span)
            {
                StepForward(cpu, memory);
            }
        }
    }

    private async Task StepBackAsync(double cpu, double memory, TimeSpan lasted, CancellationToken ct)
    {
        _steppedBack = true;
        var did = new List<string>();
        if (_options.SelfHealing)
        {
            if (SetPriority(ProcessPriorityClass.BelowNormal))
            {
                did.Add("lowered its own priority so the device's own work goes first");
            }

            var before = Environment.WorkingSet;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            var given = (before - Environment.WorkingSet) / 1048576;
            did.Add(given > 0 ? string.Create(CultureInfo.InvariantCulture, $"gave back {given} MB of its memory") : "released the memory it did not need");
        }

        var (summary, table) = await TopProcessesAsync(ct);
        var message = string.Create(CultureInfo.InvariantCulture, $"The device is overloaded: CPU {cpu:0}% and memory {memory:0}% for {lasted.TotalMinutes:0} minutes.");
        if (did.Count > 0)
        {
            message += " The agent " + string.Join(" and ", did) + ".";
        }

        if (summary.Length > 0)
        {
            message += " Using the most: " + summary + ".";
        }

        journal.Report(LoadComponent, Overloaded, ProblemCategory.Device, ProblemSeverity.Warning, message, table);
        logger.LogWarning("{Message}", message);
    }

    private void StepForward(double cpu, double memory)
    {
        _steppedBack = false;
        if (_options.SelfHealing)
        {
            SetPriority(ProcessPriorityClass.Normal);
        }

        journal.Clear(LoadComponent, Overloaded, ProblemCategory.Device, ProblemSeverity.Warning,
            "The device was overloaded.",
            string.Create(CultureInfo.InvariantCulture, $"CPU ({cpu:0}%) and memory ({memory:0}%) are back to normal and the agent runs at normal priority again"));
        logger.LogInformation("The device is no longer overloaded (CPU {Cpu:0}%, memory {Memory:0}%); normal priority again", cpu, memory);
    }

    private bool SetPriority(ProcessPriorityClass priority)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = priority;
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or PlatformNotSupportedException or InvalidOperationException)
        {
            logger.LogDebug("Priority not changed: {Error}", ex.Message);
            return false;
        }
    }

    /// <summary>The programs using the most CPU (over one second) and memory: a short line for the message and a table for the details.</summary>
    internal static async Task<(string Summary, string Table)> TopProcessesAsync(CancellationToken ct)
    {
        var first = Snapshot();
        await Task.Delay(TimeSpan.FromSeconds(1), ct);
        var second = Snapshot();
        var cores = Math.Max(1, Environment.ProcessorCount);
        var rows = second.Select(p => (p.Key, p.Value.Name, p.Value.MemoryMb,
                Cpu: first.TryGetValue(p.Key, out var earlier) && p.Value.Cpu is { } now && earlier.Cpu is { } then ? Math.Max(0, (now - then).TotalMilliseconds / 10.0 / cores) : 0))
            .ToList();
        var byCpu = rows.OrderByDescending(r => r.Cpu).Take(5).ToList();
        var byMemory = rows.OrderByDescending(r => r.MemoryMb).Take(5).ToList();
        var summary = string.Join(", ", byCpu.Take(3).Where(r => r.Cpu >= 1).Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Name} {r.Cpu:0}% CPU"))
            .Concat(byMemory.Take(3).Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Name} {r.MemoryMb} MB"))));
        var table = new StringBuilder("Most CPU (share of all cores over one second):\n");
        foreach (var r in byCpu)
        {
            table.Append(CultureInfo.InvariantCulture, $"  {r.Name} (pid {r.Key}): {r.Cpu:0.0}% CPU, {r.MemoryMb} MB\n");
        }

        table.Append("Most memory (working set):\n");
        foreach (var r in byMemory)
        {
            table.Append(CultureInfo.InvariantCulture, $"  {r.Name} (pid {r.Key}): {r.MemoryMb} MB, {r.Cpu:0.0}% CPU\n");
        }

        return (summary, table.ToString());
    }

    private static Dictionary<int, (string Name, long MemoryMb, TimeSpan? Cpu)> Snapshot()
    {
        var result = new Dictionary<int, (string, long, TimeSpan?)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    TimeSpan? cpu;
                    try
                    {
                        cpu = process.TotalProcessorTime;
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        cpu = null; // a process of the system or of another user
                    }

                    result[process.Id] = (process.ProcessName, process.WorkingSet64 / 1048576, cpu);
                }
                catch (InvalidOperationException)
                {
                    // ended in the meantime
                }
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ connection

    /// <summary>A call to the platform failed. After a few failures in a row the agent drops its connections and opens new ones.</summary>
    public void PlatformFailed(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_lock)
        {
            _downSince ??= clock.GetUtcNow();
            _failures++;
            _lastFailure = error.Message;
            if (_failures == FailuresBeforeNewConnection && _options.SelfHealing)
            {
                _newConnection = true;
                api.ResetIdentity();
                logger.LogInformation("The platform did not answer {Count} times in a row; the agent opens a new connection", _failures);
            }
        }
    }

    /// <summary>A call to the platform succeeded. An outage of some minutes is reported as over, with what the agent did meanwhile.</summary>
    public void PlatformAnswered()
    {
        lock (_lock)
        {
            if (_downSince is not { } since)
            {
                return;
            }

            var now = clock.GetUtcNow();
            var lasted = now - since;
            if (lasted >= UnreachableReported)
            {
                journal.Fixed(ConnectionComponent, Unreachable, ProblemCategory.Connection, ProblemSeverity.Warning,
                    string.Create(CultureInfo.InvariantCulture, $"The platform could not be reached for {lasted.TotalMinutes:0} minutes, from {since.UtcDateTime:HH:mm} to {now.UtcDateTime:HH:mm} UTC."),
                    _newConnection
                        ? "the agent opened a new connection, kept its readings in the local buffer and sent them once the platform answered again"
                        : "the agent kept its readings in the local buffer and sent them once the platform answered again",
                    _lastFailure is null ? null : "Last error: " + _lastFailure, _failures, since);
            }

            _downSince = null;
            _failures = 0;
            _lastFailure = null;
            _newConnection = false;
        }
    }
}
