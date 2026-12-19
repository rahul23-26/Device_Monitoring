using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Training;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Training;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>Automatic training: the shared trainer, the device's reading log, the upload of its readings and the training on the device.</summary>
public sealed class TrainingTests : IDisposable
{
    private static readonly string[] Features = ["cpu_pct", "disk_used_pct", "mem_used_pct", "net_rx_kbps", "net_tx_kbps"];
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

    private readonly AgentTestKit _kit = new();
    private readonly FakeTimeProvider _clock = new(Start);

    public void Dispose() => _kit.Dispose();

    /// <summary>A quiet PC: network follows the CPU, memory moves slowly, the disk barely changes. Ordinal feature order.</summary>
    private static List<double[]> Normal(int count, int seed = 7, double disk = 61.2)
    {
        var rnd = new Random(seed);
        var rows = new List<double[]>();
        for (var i = 0; i < count; i++)
        {
            var load = 12 + (6 * Math.Sin(i / 40.0)) + Gauss(rnd, 1.5);
            rows.Add([load, disk + Gauss(rnd, 0.01), 55 + (0.4 * load) + Gauss(rnd, 0.5), 40 + (10 * load) + Gauss(rnd, 15), 20 + (4 * load) + Gauss(rnd, 6)]);
        }

        return rows;
    }

    private static double Gauss(Random rnd, double sd) => sd * Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());

    private static SensorSample Sample(DateTimeOffset ts, IReadOnlyList<string> features, double[] row) =>
        new(ts, features.Select((f, i) => (f, row[i])).ToDictionary(p => p.f, p => p.Item2));

    private ReadingLog Log(int everySeconds = 10) => new(_kit.Options.TrainingDirectory, everySeconds, 7, NullLogger.Instance);

    private static void Fill(ReadingLog log, List<double[]> rows, DateTimeOffset from)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.True(log.Append(Sample(from.AddSeconds(10 * i), Features, rows[i])));
        }
    }

    // ------------------------------------------------------------------ the shared trainer

    [Fact]
    public async Task Score_computes_what_the_onnx_model_outputs()
    {
        var rows = Normal(600);
        var outcome = ModelTraining.TrainAndTest(Features, rows);
        var dir = Path.Combine(_kit.Root, "scored");
        Directory.CreateDirectory(Path.Combine(dir, "model"));
        await File.WriteAllBytesAsync(Path.Combine(dir, "model", "model.onnx"), outcome.Onnx);
        var manifest = _kit.BuildPackage().Manifest with { Inputs = [new TensorSpec("input", "float32", [-1, Features.Length])] };
        using var runtime = new OnnxInProcessRuntime();
        await runtime.LoadAsync(dir, manifest, CancellationToken.None);

        var outlier = rows[3].ToArray();
        outlier[0] = 95;
        outlier[3] = 20;
        foreach (var row in new[] { rows[0], rows[250], rows[599], outlier })
        {
            var onnx = (await runtime.InferAsync(row.Select(v => (float)v).ToArray(), [1, Features.Length], CancellationToken.None)).Values[0];
            var computed = ModelTraining.Score(outcome.Weights, row);
            Assert.True(Math.Abs(onnx - computed) <= 1e-3 * Math.Max(1, Math.Abs(computed)), $"onnx {onnx} vs computed {computed}");
        }
    }

    [Fact]
    public void A_model_is_trained_on_the_older_readings_and_tested_on_the_newest()
    {
        var rows = Normal(1000);
        var outcome = ModelTraining.TrainAndTest(Features, rows);

        Assert.Equal(200, outcome.Holdout.Samples);
        Assert.Equal(800, outcome.TrainingSamples);
        Assert.Equal(outcome.Report.SuggestedThreshold, outcome.Holdout.Threshold);
        Assert.True(ModelTraining.Passes(outcome.Holdout), $"false alarms {outcome.Holdout.FalseAlarmRate}");
        Assert.Equal(Features, outcome.Baseline.Keys.Order(StringComparer.Ordinal));
        Assert.True(outcome.Onnx.Length > 100);

        // A load the PC never had is flagged by the trained model.
        var spike = rows[^1].ToArray();
        spike[0] = 98;
        spike[3] = 5;
        Assert.True(ModelTraining.Score(outcome.Weights, spike) > outcome.Holdout.Threshold);

        Assert.Throws<InvalidOperationException>(() => ModelTraining.TrainAndTest(Features, rows.Take(ModelTraining.MinimumSamples - 1).ToList()));
        Assert.Throws<InvalidOperationException>(() => ModelTraining.TrainAndTest(["only"], rows.Select(r => new[] { r[0] }).ToList()));
    }

    [Fact]
    public void A_new_model_replaces_the_one_in_use_only_when_it_is_needed_or_clearly_better()
    {
        HoldoutResult Result(double rate) => new(500, 1, rate, 0.2, 0.8, 1.5);

        Assert.False(ModelTraining.Compare(Result(0.05), null).Replace); // fails its own test
        Assert.True(ModelTraining.Compare(Result(0.01), null).Replace); // nothing runs yet
        Assert.True(ModelTraining.Compare(Result(0.01), Result(0.2)).Replace); // the model in use no longer fits
        Assert.True(ModelTraining.Compare(Result(0.002), Result(0.015)).Replace); // clearly better
        var (replace, reason) = ModelTraining.Compare(Result(0.01), Result(0.012));
        Assert.False(replace); // about as good: the working model stays
        Assert.Contains("still fits", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_models_leave_out_readings_that_describe_the_machine()
    {
        var a = new DeviceReadings("PC-A", Features, Normal(400, seed: 1, disk: 30));
        var b = new DeviceReadings("PC-B", Features, Normal(400, seed: 2, disk: 80));
        var c = new DeviceReadings("PC-C", [.. Features.Append("gpu_pct").Order(StringComparer.Ordinal)], Normal(400, seed: 3, disk: 55).Select(r => new[] { r[0], r[1], 4.0, r[2], r[3], r[4] }).ToList()); // gpu_pct sorts third

        var choice = ModelTraining.ChooseSharedFeatures([a, b, c]);

        Assert.Equal(["disk_used_pct"], choice.MachineSpecific);
        Assert.Equal(["cpu_pct", "mem_used_pct", "net_rx_kbps", "net_tx_kbps"], choice.Kept); // gpu_pct: only one device has it
        Assert.Equal(ModelTraining.SchemaKey(Features), ModelTraining.SchemaKey(Features.Reverse()));
        Assert.NotEqual(ModelTraining.SchemaKey(Features), ModelTraining.SchemaKey(choice.Kept));
        Assert.Equal([30, 30], ModelTraining.Project(Features, [[1, 30, 2, 3, 4], [5, 30, 6, 7, 8]], ["disk_used_pct"]).Select(r => r[0]));
    }

    // ------------------------------------------------------------------ the device's reading log

    [Fact]
    public void The_log_keeps_one_reading_every_ten_seconds_per_feature_set()
    {
        using var log = Log();
        var rows = Normal(40);
        for (var i = 0; i < 40; i++)
        {
            log.Append(Sample(Start.AddSeconds(2.5 * i), Features, rows[i])); // four samples a second... every 2.5 s
        }

        var all = log.ReadAll();
        Assert.Equal(10, all.Count);
        Assert.Equal(Features, all.Features);
        Assert.Equal(Start.AddSeconds(90), all.Times[^1]);
        Assert.Equal(rows[36], all.Rows[^1]);
        Assert.Equal(10, log.CountAll());

        // Another sensor: a new file; the newest feature set is the one trained on, older readings are still sent.
        string[] other = ["cpu_pct", "mem_used_pct"];
        Assert.True(log.Append(Sample(Start.AddMinutes(5), other, [10, 50])));
        Assert.Equal(other, log.ReadAll().Features);
        Assert.Equal(1, log.ReadAll().Count);
        Assert.Equal(11, log.CountAll());
        var first = log.ReadAfter(DateTimeOffset.MinValue, 4);
        Assert.Equal(Features, first.Features);
        Assert.Equal(4, first.Count);
        var rest = log.ReadAfter(first.Times[^1], 100);
        Assert.Equal(6, rest.Count);
        Assert.Equal(other, log.ReadAfter(rest.Times[^1], 100).Features);
        Assert.Equal(0, log.ReadAfter(Start.AddMinutes(5), 100).Count);

        // Readings a platform model cannot use are not kept.
        Assert.False(log.Append(Sample(Start.AddMinutes(6), ["cpu pct", "mem"], [1, 2])));
        Assert.False(log.Append(Sample(Start.AddMinutes(7), ["cpu_pct"], [1])));
        Assert.False(log.Append(Sample(Start.AddMinutes(8), other, [double.NaN, 2])));
    }

    [Fact]
    public void After_a_restart_the_log_continues_its_file_and_old_files_are_deleted()
    {
        var rows = Normal(5);
        using (var log = Log())
        {
            Fill(log, rows, Start);
        }

        using (var log = Log())
        {
            Fill(log, rows, Start.AddMinutes(1));
            Assert.Single(Directory.GetFiles(_kit.Options.TrainingDirectory, "readings-*.csv"));
            Assert.Equal(10, log.ReadAll().Count);

            // Eight days later the first file is older than the seven days kept.
            Fill(log, rows, Start.AddDays(8));
            var files = Directory.GetFiles(_kit.Options.TrainingDirectory, "readings-*.csv");
            Assert.Single(files);
            Assert.StartsWith("readings-20261227-", Path.GetFileName(files[0]), StringComparison.Ordinal);
            Assert.Equal(5, log.CountAll());
        }
    }

    // ------------------------------------------------------------------ upload to the platform

    [Fact]
    public async Task Readings_go_to_the_platform_in_order_and_are_kept_while_it_cannot_take_them()
    {
        using var log = Log();
        Fill(log, Normal(ReadingUploader.BatchSize + 20), Start);
        var status = HttpStatusCode.NotFound;
        var received = new List<AgentReadingBatch>();
        var handler = new FakeHttpHandler((request, _) =>
        {
            Assert.Equal("/api/agent/training/readings", request.RequestUri!.AbsolutePath);
            var batch = JsonSerializer.Deserialize(request.Content!.ReadAsStream(), AgentJsonContext.Default.AgentReadingBatch)!;
            if (status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(status);
            }

            received.Add(batch);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TrainingReadingsAck(batch.Readings.Count), AgentJsonContext.Default.TrainingReadingsAck) };
        });
        using var api = new PlatformApiClient(_kit.OptionsWrapper, new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance), NullLogger<PlatformApiClient>.Instance, handler);
        using var faults = new FaultInjection();
        var uploader = new ReadingUploader(log, api, faults, _kit.OptionsWrapper, NullLogger<ReadingUploader>.Instance);

        Assert.Equal(ReadingUploader.NotSupported, await uploader.SendAsync(CancellationToken.None)); // an older platform
        status = HttpStatusCode.ServiceUnavailable;
        Assert.Equal(ReadingUploader.Unavailable, await uploader.SendAsync(CancellationToken.None));
        Assert.Equal(DateTimeOffset.MinValue, uploader.Position);

        status = HttpStatusCode.OK;
        Assert.Equal(TimeSpan.FromSeconds(1), await uploader.SendAsync(CancellationToken.None)); // more to send
        Assert.Equal(ReadingUploader.Interval, await uploader.SendAsync(CancellationToken.None));
        Assert.Equal(ReadingUploader.Interval, await uploader.SendAsync(CancellationToken.None)); // nothing new
        Assert.Equal([ReadingUploader.BatchSize, 20], received.Select(b => b.Readings.Count));
        Assert.Equal(Features, received[0].Features);
        Assert.Equal(ReadingUploader.BatchSize + 20, received[1].DeviceSampleCount);
        Assert.Equal(Start.AddSeconds(10 * (ReadingUploader.BatchSize + 19)), uploader.Position);

        // Refused readings are not offered again.
        log.Append(Sample(Start.AddHours(3), Features, Normal(1)[0]));
        status = HttpStatusCode.BadRequest;
        Assert.Equal(ReadingUploader.Interval, await uploader.SendAsync(CancellationToken.None));
        Assert.Equal(Start.AddHours(3), uploader.Position);
    }

    // ------------------------------------------------------------------ training on the device

    private sealed record Platform(FakeHttpHandler Handler, List<AgentTrainingRun> Runs)
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    }

    private (AutoTrainer Trainer, Platform Platform, ModelStore Store, IDisposable Cleanup) Trainer(ReadingLog log)
    {
        _kit.Options.TrainingMinSamples = 600;
        _kit.Options.TrainingRetrainSamples = 300;
        var runs = new List<AgentTrainingRun>();
        Platform? platform = null;
        var handler = new FakeHttpHandler((request, _) =>
        {
            Assert.Equal("/api/agent/training/runs", request.RequestUri!.AbsolutePath);
            if (platform!.Status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(platform.Status);
            }

            var run = JsonSerializer.Deserialize(request.Content!.ReadAsStream(), AgentJsonContext.Default.AgentTrainingRun)!;
            runs.Add(run);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new TrainingRunAck(run.Outcome == AgentTrainingOutcomes.Candidate ? "Received" : "Kept"), AgentJsonContext.Default.TrainingRunAck) };
        });
        platform = new Platform(handler, runs);
        var api = new PlatformApiClient(_kit.OptionsWrapper, new CertificateStore(_kit.OptionsWrapper, NullLogger<CertificateStore>.Instance), NullLogger<PlatformApiClient>.Instance, handler);
        var faults = new FaultInjection();
        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        var trainer = new AutoTrainer(log, api, () => new OnnxInProcessRuntime(), store, _kit.State, faults, _kit.OptionsWrapper, _clock, NullLogger<AutoTrainer>.Instance);
        return (trainer, platform, store, new Both(api, faults));
    }

    private sealed class Both(IDisposable a, IDisposable b) : IDisposable
    {
        public void Dispose()
        {
            a.Dispose();
            b.Dispose();
        }
    }

    /// <summary>Installs a trained model as the platform would deliver it: signed package, its readings as the baseline, its own threshold.</summary>
    private PackageManifest Install(ModelStore store, AgentTrainingRun run)
    {
        var onnx = Convert.FromBase64String(run.ModelBase64!);
        var versionId = Guid.CreateVersion7();
        var dir = store.VersionDirectory(versionId);
        Directory.CreateDirectory(Path.Combine(dir, "model"));
        File.WriteAllBytes(Path.Combine(dir, "model", "model.onnx"), onnx);
        var manifest = _kit.BuildPackage().Manifest with
        {
            VersionId = versionId,
            ModelName = "auto-dev-test-001",
            Version = "1.0.1",
            Inputs = [new TensorSpec("input", "float32", [-1, run.Features.Count])],
            Files = [new ManifestFile("model/model.onnx", Shared.Security.Sha256Hex.Compute(onnx), onnx.Length)],
            BaselineStats = run.Baseline!,
            AnomalyThreshold = run.Threshold,
        };
        _kit.State.SetActiveModel(manifest);
        return manifest;
    }

    [Fact]
    public async Task The_device_trains_its_own_model_once_it_has_enough_readings_and_sends_it_to_the_platform()
    {
        using var log = Log();
        var (trainer, platform, store, cleanup) = Trainer(log);
        using var _ = cleanup;
        Fill(log, Normal(599), Start);
        Assert.Equal("599 of 600 readings", trainer.NotDue(log.ReadAll()));
        Assert.Null(await trainer.CheckAsync(CancellationToken.None));

        Fill(log, Normal(1, seed: 9), Start.AddSeconds(5990));
        var run = await trainer.CheckAsync(CancellationToken.None);
        Assert.NotNull(run);
        Assert.Equal(AgentTrainingOutcomes.Candidate, run.Outcome);
        Assert.Equal("no model runs on this device yet", run.Reason);
        Assert.Equal(Features, run.Features);
        Assert.Equal(600, run.Samples);
        Assert.Equal(120, run.HoldoutSamples);
        Assert.True(run.Threshold >= 1);
        Assert.NotNull(run.ModelBase64);
        Assert.Equal(Features, run.Baseline!.Keys.Order(StringComparer.Ordinal));
        Assert.Single(Directory.GetFiles(Path.Combine(_kit.Options.TrainingDirectory, "models"), "*.onnx")); // kept on the device too

        // The result waits on the device until the platform has it.
        platform.Status = HttpStatusCode.ServiceUnavailable;
        Assert.False(await trainer.SendPendingAsync(CancellationToken.None));
        platform.Status = HttpStatusCode.OK;
        Assert.True(await trainer.SendPendingAsync(CancellationToken.None));
        Assert.Equal(run.RunId, Assert.Single(platform.Runs).RunId);
        Assert.True(await trainer.SendPendingAsync(CancellationToken.None)); // nothing left
        Assert.Single(platform.Runs);

        // Not again until enough new readings came in.
        Assert.Equal("0 of 300 new readings since the last training", trainer.NotDue(log.ReadAll()));
    }

    [Fact]
    public async Task A_training_that_gave_no_model_is_tried_again_after_an_hour_and_not_after_a_day()
    {
        using var log = Log();
        var (trainer, platform, store, cleanup) = Trainer(log);
        using var _ = cleanup;
        _kit.Options.TrainingRetrySamples = 60;

        // The PC got a new workload shortly before its first training: the newest readings, which test the model, are unlike the ones it learnt.
        static double[] Busy(double[] r) => [r[0] + 45, r[1], r[2] + 20, r[3] + 900, r[4] + 300];
        Fill(log, Normal(520), Start);
        Fill(log, [.. Normal(80, seed: 11).Select(Busy)], Start.AddSeconds(5200));
        var first = await trainer.CheckAsync(CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal(AgentTrainingOutcomes.Rejected, first.Outcome);
        Assert.True(first.FalseAlarmRate > 0.02, $"false alarms {first.FalseAlarmRate}");
        Assert.Null(first.ModelBase64);
        Assert.Equal("0 of 60 new readings since the last training, which gave no model", trainer.NotDue(log.ReadAll()));

        // Before the hour is over nothing happens; after it the older readings include the new workload and the model passes.
        Fill(log, [.. Normal(59, seed: 12).Select(Busy)], Start.AddSeconds(6000));
        Assert.Equal("59 of 60 new readings since the last training, which gave no model", trainer.NotDue(log.ReadAll()));
        Assert.Null(await trainer.CheckAsync(CancellationToken.None));
        Fill(log, [.. Normal(141, seed: 13).Select(Busy)], Start.AddSeconds(6590));
        var second = await trainer.CheckAsync(CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal(AgentTrainingOutcomes.Candidate, second.Outcome);
        Assert.Equal(800, second.Samples);
        Assert.NotNull(second.ModelBase64);

        // A model: back to the usual wait.
        Assert.Equal("0 of 300 new readings since the last training", trainer.NotDue(log.ReadAll()));
        Assert.Empty(platform.Runs); // CheckAsync keeps the result; SendPendingAsync sends it
    }

    [Fact]
    public async Task A_new_model_that_is_not_better_leaves_the_working_one_in_place()
    {
        using var log = Log();
        var (trainer, platform, store, cleanup) = Trainer(log);
        using var _ = cleanup;
        Fill(log, Normal(900), Start);
        var first = await trainer.TrainAsync(log.ReadAll(), CancellationToken.None);
        Assert.Equal(AgentTrainingOutcomes.Candidate, first.Outcome);
        var manifest = Install(store, first);

        var again = await trainer.TrainAsync(log.ReadAll(), CancellationToken.None);
        Assert.Equal(AgentTrainingOutcomes.Kept, again.Outcome);
        Assert.Equal("1.0.1", again.CurrentModelVersion);
        Assert.NotNull(again.CurrentFalseAlarmRate);
        Assert.Null(again.ModelBase64); // nothing to deploy
        Assert.Null(again.Baseline);

        // The PC changed (a new workload): the model in use now flags its normal readings, the new one fits them.
        var changed = Normal(900, seed: 11).Select(r => new[] { r[0] + 45, r[1], r[2] + 20, r[3] + 900, r[4] + 300 }).ToList();
        Fill(log, changed, Start.AddDays(1));
        var retrained = await trainer.TrainAsync(log.ReadAll(), CancellationToken.None);
        Assert.Equal(AgentTrainingOutcomes.Candidate, retrained.Outcome);
        Assert.True(retrained.CurrentFalseAlarmRate > 0.02, $"in use {retrained.CurrentFalseAlarmRate}");
        Assert.Equal(manifest.Version, retrained.CurrentModelVersion);
        Assert.Empty(platform.Runs); // TrainAsync only decides; CheckAsync keeps and sends
    }
}
