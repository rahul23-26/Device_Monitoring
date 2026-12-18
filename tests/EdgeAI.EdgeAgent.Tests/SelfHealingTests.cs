using System.Net;
using System.Text.Json;
using EdgeAI.EdgeAgent.Background;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Logging;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Problems;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>What the agent reports about its device, and what it repairs by itself.</summary>
public sealed class SelfHealingTests : IDisposable
{
    private readonly AgentTestKit _kit = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));

    public void Dispose() => _kit.Dispose();

    // ------------------------------------------------------------------ journal

    [Fact]
    public void Journal_counts_repeats_and_keeps_the_order_of_happened_and_fixed()
    {
        var journal = new ProblemJournal(_clock);
        journal.Report("device.disk", "device.disk_low", ProblemCategory.Device, ProblemSeverity.Warning, "Disk almost full");
        _clock.Advance(TimeSpan.FromMinutes(5));
        journal.Report("device.disk", "device.disk_low", ProblemCategory.Device, ProblemSeverity.Error, "Disk almost full, 1% free");
        Assert.True(journal.IsOpen("device.disk", "device.disk_low"));

        Assert.True(journal.Clear("device.disk", "device.disk_low", ProblemCategory.Device, ProblemSeverity.Warning, "Disk was almost full", "free again"));
        Assert.False(journal.Clear("device.disk", "device.disk_low", ProblemCategory.Device, ProblemSeverity.Warning, "again", "nothing open")); // not open any more
        journal.Report("device.disk", "device.disk_low", ProblemCategory.Device, ProblemSeverity.Warning, "Full again");

        var sent = journal.Take(100);
        Assert.Equal(3, sent.Count);
        Assert.False(sent[0].Fixed);
        Assert.Equal(2, sent[0].Count);
        Assert.Equal(ProblemSeverity.Error, sent[0].Severity); // the worse one wins
        Assert.Equal(_clock.GetUtcNow().AddMinutes(-5), sent[0].FirstAt);
        Assert.True(sent[1].Fixed);
        Assert.Equal(0, sent[1].Count);
        Assert.Equal("free again", sent[1].Fix);
        Assert.False(sent[2].Fixed); // a new incident after the fix stays apart
        Assert.Equal(0, journal.Count);

        journal.Report("agent.x", "agent.x.1", ProblemCategory.Runtime, ProblemSeverity.Error, "later");
        journal.PutBack(sent);
        var again = journal.Take(100);
        Assert.Equal(4, again.Count);
        Assert.Equal("later", again[^1].Message); // what could not be sent goes before what came meanwhile
    }

    [Fact]
    public void Journal_is_bounded()
    {
        var journal = new ProblemJournal(_clock);
        for (var i = 0; i < ProblemJournal.MaxPending + 25; i++)
        {
            journal.Report("agent.test", $"agent.test.{i}", ProblemCategory.Runtime, ProblemSeverity.Error, "x");
        }

        Assert.Equal(ProblemJournal.MaxPending, journal.Count);
        Assert.Equal(25, journal.Dropped);
        Assert.Equal("agent.test.25", journal.Take(1)[0].Code); // the oldest went
    }

    [Fact]
    public void Error_lines_of_the_agent_become_problems_with_a_stable_code()
    {
        var journal = new ProblemJournal(_clock);
        using var factory = LoggerFactory.Create(b => b.AddProvider(new ProblemLoggerProvider(journal)));
        var logger = factory.CreateLogger("EdgeAI.EdgeAgent.Inference.InferencePipeline");
        logger.LogError("Could not load active model {Version}: {Code}", "1.0.2", "load_failed");
        logger.LogError("Could not load active model {Version}: {Code}", "1.0.3", "load_failed");
        logger.LogWarning("A warning is not a problem");
        factory.CreateLogger("EdgeAI.EdgeAgent.Problems.ProblemUploader").LogError("The sender does not report itself");
        factory.CreateLogger("EdgeAI.EdgeAgent.Deployment.DeploymentExecutor").LogCritical(new InvalidOperationException("boom"), "Install failed");

        var sent = journal.Take(100);
        Assert.Equal(2, sent.Count);
        var load = sent[0];
        Assert.Equal("agent.inferencepipeline", load.Component);
        Assert.Matches("^agent\\.inferencepipeline\\.[0-9a-f]{8}$", load.Code);
        Assert.Equal(2, load.Count);
        Assert.Equal("Could not load active model 1.0.3: load_failed", load.Message);
        Assert.Equal(ProblemCategory.Runtime, load.Category);
        Assert.Equal(ProblemCategory.Deployment, sent[1].Category);
        Assert.Equal(ProblemSeverity.Critical, sent[1].Severity);
        Assert.Contains("InvalidOperationException: boom", sent[1].Detail, StringComparison.Ordinal);
        Assert.Equal(ProblemLoggerProvider.Fingerprint("Could not load active model {Version}: {Code}"), load.Code.Split('.')[^1]);
    }

    // ------------------------------------------------------------------ uploader

    [Fact]
    public async Task Uploader_sends_reports_and_keeps_them_while_the_platform_cannot_take_them()
    {
        var journal = new ProblemJournal(_clock);
        journal.Report("agent.test", "agent.test.one", ProblemCategory.Runtime, ProblemSeverity.Error, "one");
        var status = HttpStatusCode.NotFound;
        AgentErrorBatch? received = null;
        var handler = new FakeHttpHandler((request, _) =>
        {
            Assert.Equal("/api/agent/errors", request.RequestUri!.AbsolutePath);
            received = JsonSerializer.Deserialize(request.Content!.ReadAsStream(), AgentJsonContext.Default.AgentErrorBatch);
            return new HttpResponseMessage(status);
        });
        using var api = new PlatformApiClient(_kit.OptionsWrapper, new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance), NullLogger<PlatformApiClient>.Instance, handler);
        using var faults = new FaultInjection();
        var uploader = new ProblemUploader(journal, api, faults, NullLogger<ProblemUploader>.Instance);

        Assert.Equal(ProblemUploader.NotSupported, await uploader.SendAsync(CancellationToken.None)); // an older platform
        Assert.Equal(1, journal.Count);

        status = HttpStatusCode.ServiceUnavailable;
        Assert.Equal(ProblemUploader.Unavailable, await uploader.SendAsync(CancellationToken.None));
        Assert.Equal(1, journal.Count);

        status = HttpStatusCode.NoContent;
        Assert.Equal(ProblemUploader.Interval, await uploader.SendAsync(CancellationToken.None));
        Assert.Equal(0, journal.Count);
        Assert.Equal("agent.test.one", Assert.Single(received!.Errors).Code);
    }

    // ------------------------------------------------------------------ Windows event log

    [Fact]
    public void Windows_event_log_entries_are_read_from_wevtutil_output()
    {
        const string xml = """
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-Kernel-Power' Guid='{331c3b3a-2005-44c2-ac5e-77220c37d6b4}'/><EventID>41</EventID><Version>9</Version><Level>1</Level><TimeCreated SystemTime='2026-12-18T08:01:40.1723197Z'/><EventRecordID>20821</EventRecordID><Channel>System</Channel></System><EventData><Data Name='BugcheckCode'>0</Data></EventData><RenderingInfo Culture='en-IN'><Message>The system has rebooted without cleanly shutting down first.&#13;&#10;This error could be caused if the system stopped responding.</Message><Level>Critical</Level></RenderingInfo></Event>
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Service Control Manager'/><EventID Qualifiers='49152'>7034</EventID><Level>2</Level><TimeCreated SystemTime='2026-12-18T08:00:45.2432077Z'/><EventRecordID>20810</EventRecordID><Channel>System</Channel></System><EventData><Data Name='param1'>Print Spooler</Data><Data Name='param2'>1</Data></EventData></Event>
            """;
        var events = WindowsEventLog.Parse("System", xml);

        Assert.Equal(2, events.Count);
        var power = events[0];
        Assert.Equal(("Microsoft-Windows-Kernel-Power", 41, 1, 20821L), (power.Provider, power.EventId, power.Level, power.RecordId));
        Assert.Equal(new DateTimeOffset(2026, 12, 18, 8, 1, 40, TimeSpan.Zero), power.At.AddTicks(-power.At.Ticks % TimeSpan.TicksPerSecond));
        Assert.StartsWith("The system has rebooted without cleanly shutting down first.\nThis error", power.Message, StringComparison.Ordinal);
        Assert.Equal("Print Spooler; 1", events[1].Message); // no text on this machine: the data fields
        Assert.Empty(WindowsEventLog.Parse("System", "   "));
    }

    [Fact]
    public async Task Windows_event_log_can_be_read_on_this_machine()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var newest = await WindowsEventLog.NewestRecordAsync("System", CancellationToken.None);
        Assert.True(newest > 0);
        var events = await WindowsEventLog.QueryAsync("System", Math.Max(1, newest - 5000), CancellationToken.None);
        Assert.All(events, e => Assert.InRange(e.Level, 1, 2));
        Assert.True(events.Count <= WindowsEventLog.MaxPerRead);
    }

    // ------------------------------------------------------------------ repairs

    [Fact]
    public void A_crash_left_by_the_supervisor_is_reported_once_as_fixed()
    {
        new CrashReport(unchecked((int)0xE0434352), _clock.GetUtcNow().AddMinutes(-1), 30, 2, "line one\nline two").Write(_kit.Root);
        var journal = new ProblemJournal(_clock);
        using var buffer = new SqliteBuffer(Path.Combine(_kit.Root, "buffer.db"), 16);
        var healer = Healer(journal, buffer);

        healer.ReportStart();
        healer.ReportStart();

        var crash = Assert.Single(journal.Take(100));
        Assert.Equal((SelfHealer.SupervisorComponent, SelfHealer.Crashed, true, 2), (crash.Component, crash.Code, crash.Fixed, crash.Count));
        Assert.Contains("0xE0434352: an unhandled .NET exception", crash.Message, StringComparison.Ordinal);
        Assert.Contains("2 times, the last time after 30 s", crash.Fix, StringComparison.Ordinal);
        Assert.EndsWith("line one\nline two", crash.Detail, StringComparison.Ordinal);
        Assert.False(File.Exists(CrashReport.PathIn(_kit.Root)));
    }

    [Fact]
    public void A_damaged_buffer_is_set_aside_and_replaced()
    {
        var path = Path.Combine(_kit.Root, "buffer.db");
        File.WriteAllText(path, "this is not a database, it was cut off by a power failure .......................................................");

        using var buffer = new SqliteBuffer(path, 16);
        buffer.Enqueue(BufferKind.DeviceSample, Guid.NewGuid(), [1, 2, 3]);

        Assert.Equal(1, buffer.Count());
        Assert.NotNull(buffer.Recovery);
        Assert.True(File.Exists(buffer.Recovery.SetAsidePath));
        Assert.Contains(SqliteBuffer.DamagedMarker, buffer.Recovery.SetAsidePath, StringComparison.Ordinal);

        var journal = new ProblemJournal(_clock);
        Healer(journal, buffer).ReportStart();
        var report = Assert.Single(journal.Take(100));
        Assert.Equal((SelfHealer.BufferDamaged, true), (report.Code, report.Fixed));
        Assert.Contains("moved aside as buffer.db.damaged-", report.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_full_disk_makes_the_agent_remove_its_own_old_files()
    {
        var logs = Path.Combine(_kit.Root, "logs");
        Directory.CreateDirectory(logs);
        var old = AgentLogFile.FileFor(logs, DateOnly.FromDateTime(DateTime.Now).AddDays(-5));
        var today = AgentLogFile.FileFor(logs, DateOnly.FromDateTime(DateTime.Now));
        File.WriteAllBytes(old, new byte[300_000]);
        File.WriteAllBytes(today, new byte[1000]);
        Directory.CreateDirectory(_kit.Options.DownloadsDirectory);
        var abandoned = Path.Combine(_kit.Options.DownloadsDirectory, "old.edgepkg.part");
        File.WriteAllBytes(abandoned, new byte[200_000]);
        File.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddDays(-3));
        var fresh = Path.Combine(_kit.Options.DownloadsDirectory, "running.edgepkg.part");
        File.WriteAllBytes(fresh, new byte[1000]);
        File.WriteAllBytes(Path.Combine(_kit.Root, "buffer.db" + SqliteBuffer.DamagedMarker + "20261201000000"), new byte[100_000]);

        // Every disk counts as almost full with a limit above 100%: the clean-up runs, and the disk stays "full".
        _kit.Options.DiskLowPercent = 101;
        var journal = new ProblemJournal(_clock);
        using var buffer = new SqliteBuffer(_kit.Options.BufferFile, 16);
        var healer = Healer(journal, buffer, clock: TimeProvider.System);
        healer.CheckDisk();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(today));
        Assert.False(File.Exists(abandoned));
        Assert.True(File.Exists(fresh));
        Assert.Empty(Directory.EnumerateFiles(_kit.Root, "buffer.db" + SqliteBuffer.DamagedMarker + "*"));
        var report = Assert.Single(journal.Take(100));
        Assert.Equal((SelfHealer.DiskLow, false), (report.Code, report.Fixed));
        Assert.Matches("The agent removed 0\\.[5-7] MB of its own files", report.Message);
        Assert.Contains("log files older than two days", report.Detail, StringComparison.Ordinal);
        Assert.Contains("abandoned downloads", report.Detail, StringComparison.Ordinal);

        // Once there is space again, the open error is closed.
        _kit.Options.DiskLowPercent = 0;
        _kit.Options.DiskLowMb = 0;
        healer.CheckDisk();
        var cleared = Assert.Single(journal.Take(100));
        Assert.True(cleared.Fixed);
        Assert.Contains("enough free space again", cleared.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_overloaded_device_makes_the_agent_step_back_until_it_is_calm()
    {
        _kit.Options.OverloadMinutes = 2;
        var journal = new ProblemJournal(_clock);
        using var buffer = new SqliteBuffer(_kit.Options.BufferFile, 16);
        var healer = Healer(journal, buffer);
        var at = _clock.GetUtcNow();
        DeviceSample Sample(float cpu, int memoryUsed, int minutes) => new(Guid.NewGuid(), at.AddMinutes(minutes), cpu, memoryUsed, 1000, 0, 0, null, 0, 0, 0, 0, "test", null);

        await healer.ObserveAsync(Sample(99, 500, 0), CancellationToken.None);
        await healer.ObserveAsync(Sample(97, 500, 1), CancellationToken.None);
        Assert.False(healer.SteppedBack); // one minute is not yet an overload
        await healer.ObserveAsync(Sample(40, 970, 2), CancellationToken.None); // memory now
        Assert.True(healer.SteppedBack);
        var open = Assert.Single(journal.Take(100));
        Assert.Equal((SelfHealer.Overloaded, false), (open.Code, open.Fixed));
        Assert.Contains("lowered its own priority", open.Message, StringComparison.Ordinal);
        Assert.Contains("Most memory", open.Detail, StringComparison.Ordinal);

        await healer.ObserveAsync(Sample(90, 900, 3), CancellationToken.None); // below the limit, not yet calm
        await healer.ObserveAsync(Sample(20, 400, 4), CancellationToken.None);
        await healer.ObserveAsync(Sample(20, 400, 5), CancellationToken.None);
        Assert.True(healer.SteppedBack);
        await healer.ObserveAsync(Sample(20, 400, 6), CancellationToken.None);
        Assert.False(healer.SteppedBack);
        var calm = Assert.Single(journal.Take(100));
        Assert.True(calm.Fixed);
        Assert.Contains("normal priority again", calm.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_outage_of_the_platform_is_reported_when_it_is_back()
    {
        var journal = new ProblemJournal(_clock);
        using var buffer = new SqliteBuffer(_kit.Options.BufferFile, 16);
        var healer = Healer(journal, buffer);

        healer.PlatformFailed(new HttpRequestException("No connection could be made"));
        _clock.Advance(TimeSpan.FromMinutes(1));
        healer.PlatformAnswered(); // a short gap is normal
        Assert.Equal(0, journal.Count);

        for (var i = 0; i < 4; i++)
        {
            healer.PlatformFailed(new HttpRequestException("No connection could be made"));
            _clock.Advance(TimeSpan.FromMinutes(2));
        }

        healer.PlatformAnswered();
        var outage = Assert.Single(journal.Take(100));
        Assert.Equal((SelfHealer.Unreachable, true, 4), (outage.Code, outage.Fixed, outage.Count));
        Assert.Contains("for 8 minutes", outage.Message, StringComparison.Ordinal);
        Assert.Contains("opened a new connection", outage.Fix, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ one agent per folder

    [Fact]
    public void Only_one_agent_runs_for_a_data_folder()
    {
        var path = AgentProcess.AgentLock(_kit.Root);
        Assert.False(InstanceLock.IsHeld(path));
        using (var first = InstanceLock.TryTake(path))
        {
            Assert.NotNull(first);
            Assert.True(InstanceLock.IsHeld(path));
            Assert.Null(InstanceLock.TryTake(path));
            Assert.Equal(Environment.ProcessId, InstanceLock.Pid(path));
        }

        Assert.False(InstanceLock.IsHeld(path));
    }

    [Fact]
    public void Crash_reports_survive_the_round_trip_and_name_the_exit_code()
    {
        var report = new CrashReport(-1073741819, new DateTimeOffset(2026, 12, 18, 9, 30, 0, TimeSpan.Zero), 60, 3, "a\nb = c\n---\nd");
        report.Write(_kit.Root);
        var read = CrashReport.Read(_kit.Root)!;
        Assert.Equal(report, read);
        Assert.Equal("0xC0000005", read.ExitCodeText);
        Assert.Equal("an access violation", read.ExitMeaning);
        Assert.Equal("1", new CrashReport(1, default, 0, 1, "").ExitCodeText);
    }

    [Fact]
    public void Verbs_are_not_passed_on_to_the_host()
    {
        Assert.True(AgentProcess.IsCommand(["--background", "--quiet"]));
        Assert.False(AgentProcess.IsCommand(["--Agent:DeviceCode=X"]));
        Assert.Equal(["--Agent:DeviceCode=X"], AgentProcess.HostArguments(["--supervise", "--Agent:DeviceCode=X", "--quiet"]));
    }

    private SelfHealer Healer(ProblemJournal journal, SqliteBuffer buffer, TimeProvider? clock = null)
    {
        var api = new PlatformApiClient(_kit.OptionsWrapper, new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance), NullLogger<PlatformApiClient>.Instance,
            new FakeHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NoContent)));
        return new SelfHealer(_kit.OptionsWrapper, journal, new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance), buffer, api, clock ?? _clock, NullLogger<SelfHealer>.Instance);
    }
}
