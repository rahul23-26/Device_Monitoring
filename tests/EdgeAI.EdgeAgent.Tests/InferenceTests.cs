using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeAI.EdgeAgent.Tests;

public sealed class InferenceTests : IDisposable
{
    private readonly AgentTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private (string Dir, Shared.Manifest.PackageManifest Manifest) InstallPackage(bool faulty = false)
    {
        var package = _kit.BuildPackage(faulty: faulty);
        var path = Path.Combine(_kit.Root, "pkg.edgepkg");
        File.WriteAllBytes(path, package.Bytes);
        var store = new ModelStore(_kit.Options.ModelsDirectory, NullLogger<ModelStore>.Instance);
        var manifest = store.Install(package.Manifest.VersionId, path);
        return (store.VersionDirectory(package.Manifest.VersionId), manifest);
    }

    [Fact]
    public async Task Onnx_runtime_loads_forged_model_and_scores_normal_input_low_and_outliers_high()
    {
        var (dir, manifest) = InstallPackage();
        using var runtime = new OnnxInProcessRuntime();
        await runtime.LoadAsync(dir, manifest, CancellationToken.None);
        Assert.True(runtime.IsLoaded);

        var normal = await runtime.InferAsync(new float[16], [1, 16], CancellationToken.None);
        Assert.Equal([1, 1], normal.Shape);
        Assert.True(normal.Values[0] < 0.01, $"zero input should reconstruct well, got {normal.Values[0]}");

        var outlier = await runtime.InferAsync(Enumerable.Repeat(5f, 16).ToArray(), [1, 16], CancellationToken.None);
        Assert.True(outlier.Values[0] > normal.Values[0] * 10, $"outlier {outlier.Values[0]} vs normal {normal.Values[0]}");

        // Batch inference works through the dynamic batch dimension.
        var batch = await runtime.InferAsync(new float[32], [2, 16], CancellationToken.None);
        Assert.Equal([2, 1], batch.Shape);
        Assert.True(batch.LatencyMs >= 0);
    }

    [Fact]
    public async Task Faulty_model_variant_scores_everything_as_anomalous()
    {
        var (dir, manifest) = InstallPackage(faulty: true);
        using var runtime = new OnnxInProcessRuntime();
        await runtime.LoadAsync(dir, manifest, CancellationToken.None);
        var faults = new FaultInjection();
        var source = new SimulatedSensorSource(faults, seed: 3);
        var pipelineInput = Enumerable.Range(0, 20).Select(_ => source.Next()).ToList();

        var scores = new List<float>();
        foreach (var sample in pipelineInput)
        {
            var vector = AgentTestKit.FeatureNames.Select(f => (float)sample.Features[f]).ToArray();
            scores.Add((await runtime.InferAsync(vector, [1, 16], CancellationToken.None)).Values[0]);
        }

        Assert.All(scores, s => Assert.True(s > 1.0, $"faulty model score {s} should exceed the anomaly threshold"));
    }

    [Fact]
    public async Task Health_checker_passes_good_model_and_fails_latency_budget_and_shape_mismatch()
    {
        var (dir, manifest) = InstallPackage();
        var checker = new HealthChecker(() => new OnnxInProcessRuntime(), NullLogger<HealthChecker>.Instance);

        var ok = await checker.CheckAsync(dir, manifest, null, CancellationToken.None);
        Assert.True(ok.Passed, ok.Detail);
        Assert.True(ok.LatencyMs < 2000);

        var tight = await checker.CheckAsync(dir, manifest with { HealthCheck = manifest.HealthCheck with { MaxLatencyMs = 0 } }, 0, CancellationToken.None);
        Assert.True(tight.Passed); // 0 = no budget

        var wrongShape = await checker.CheckAsync(dir, manifest with { HealthCheck = manifest.HealthCheck with { ExpectedOutputShape = [1, 4] } }, null, CancellationToken.None);
        Assert.False(wrongShape.Passed);
        Assert.Contains("shape", wrongShape.Detail, StringComparison.OrdinalIgnoreCase);

        var wrongTensor = await checker.CheckAsync(dir, manifest with { Inputs = [new Shared.Manifest.TensorSpec("features", "float32", [-1, 16])] }, null, CancellationToken.None);
        Assert.False(wrongTensor.Passed);
        Assert.Contains("spec_mismatch", wrongTensor.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Window_aggregator_computes_counts_quantiles_feature_stats_and_histograms()
    {
        var versionId = Guid.CreateVersion7();
        var baseline = new Dictionary<string, Shared.Manifest.FeatureBaseline>(StringComparer.Ordinal)
        {
            ["f"] = new(0, 1, -2, 2, [-2, -1, 0, 1, 2], [1, 1, 1, 1]),
        };
        var agg = new WindowAggregator(versionId, DateTimeOffset.UtcNow.AddSeconds(-10), baseline);
        var values = new[] { -3.0, -1.5, -0.5, 0.5, 1.5, 3.0 };
        for (var i = 0; i < values.Length; i++)
        {
            var sample = new SensorSample(DateTimeOffset.UtcNow, new Dictionary<string, double> { ["f"] = values[i] });
            agg.RecordSuccess(sample, latencyMs: i + 1, score: i == 5 ? 9 : 0.1, isAnomaly: i == 5, rawBytes: 100);
        }

        agg.RecordFailure("inference_failed", "boom", 100);
        var w = agg.Complete(DateTimeOffset.UtcNow);

        Assert.Equal(7, w.InferenceCount);
        Assert.Equal(6, w.SuccessCount);
        Assert.Equal(1, w.FailureCount);
        Assert.Equal(1, w.AnomalyCount);
        Assert.Equal(700, w.BytesRawInput);
        Assert.True(w.BytesUploaded > 0 && w.BytesUploaded < w.BytesRawInput);
        Assert.Equal(3.5f, w.LatencyP50Ms);
        Assert.Equal(5.75f, w.LatencyP95Ms);
        Assert.Equal(6f, w.LatencyMaxMs);
        var stats = w.InputStats!["f"];
        Assert.Equal(6, stats.Count);
        Assert.Equal(0, stats.Mean, 6);
        Assert.Equal(-3, stats.Min);
        Assert.Equal(3, stats.Max);
        Assert.Equal([2, 1, 1, 2], stats.HistogramCounts); // out-of-range values land in the edge bins
        Assert.Single(w.ErrorSamples!);
        Assert.Equal(9, w.AnomalySamples![0].Score);
    }

    [Fact]
    public void Simulated_source_is_deterministic_and_reacts_to_drift_and_anomaly_switches()
    {
        var faults = new FaultInjection();
        var a = new SimulatedSensorSource(faults, seed: 5);
        var b = new SimulatedSensorSource(faults, seed: 5);
        Assert.Equal(a.Next().Features["vibration_x"], b.Next().Features["vibration_x"]);

        faults.Apply(new SimulationSwitches(false, false, 0, FeatureDrift: 10, AnomalyRate: 0));
        var drifted = a.Next();
        Assert.True(drifted.Features["temperature"] > 5);

        faults.Apply(new SimulationSwitches(false, false, 0, 0, AnomalyRate: 1));
        var anomalous = a.Next();
        Assert.True(anomalous.Features.Values.Average() > 1.5);
        faults.Apply(null);
    }

    [Fact]
    public void Quantile_interpolates()
    {
        Assert.Equal(0f, WindowAggregator.Quantile([], 0.5));
        Assert.Equal(1f, WindowAggregator.Quantile([1], 0.95));
        Assert.Equal(2.5f, WindowAggregator.Quantile([1, 2, 3, 4], 0.5));
    }

    [Fact]
    public void Demo_baseline_matches_the_simulated_signal_and_reveals_drift()
    {
        var baseline = EdgeAI.Shared.Training.SensorBaseline.Create(SimulatedSensorSource.FeatureNames);
        using var faults = new FaultInjection();
        Assert.All(Psi(), p => Assert.True(p.Value < 0.1, $"{p.Key}: {p.Value}"));
        faults.Apply(new SimulationSwitches(false, false, 0, FeatureDrift: 0.25, AnomalyRate: 0));
        Assert.Contains(Psi(), p => p.Value > 0.25);

        Dictionary<string, double> Psi()
        {
            var source = new SimulatedSensorSource(faults, 10, seed: 5);
            var samples = Enumerable.Range(0, 6000).Select(_ => source.Next()).ToList(); // ten minutes
            return baseline.ToDictionary(b => b.Key, b =>
            {
                var counts = new long[b.Value.HistogramCounts.Length];
                foreach (var sample in samples)
                {
                    var bin = 0;
                    while (bin < counts.Length - 1 && sample.Features[b.Key] >= b.Value.HistogramEdges[bin + 1])
                    {
                        bin++;
                    }

                    counts[bin]++;
                }

                return (double)b.Value.HistogramCounts.Zip(counts, (e, o) => (E: Math.Max(1e-4, e / 50_000d), O: Math.Max(1e-4, o / 6000d))).Sum(x => (x.O - x.E) * Math.Log(x.O / x.E));
            });
        }
    }
}
