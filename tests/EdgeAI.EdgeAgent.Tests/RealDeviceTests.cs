using System.Globalization;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.ModelForge;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>A real device: real metrics in, a model trained on them, scored by the agent's runtime.</summary>
public sealed class RealDeviceTests
{
    [Fact]
    public void System_sensor_source_reads_twelve_finite_metrics_of_this_machine()
    {
        var source = new SystemSensorSource(5, Path.GetTempPath(), NullLogger.Instance);
        source.Next();
        Thread.Sleep(250);
        var sample = source.Next();

        Assert.Equal("system", source.Name);
        Assert.Equal(SystemSensorSource.FeatureNames, sample.Features.Keys.ToArray());
        Assert.All(sample.Features.Values, v => Assert.True(double.IsFinite(v)));
        Assert.True(sample.Features["process_count"] > 1);
        Assert.True(sample.Features["agent_working_set_mb"] > 1);
        Assert.InRange(sample.Features["mem_used_pct"], 0, 100);
    }

    [Fact]
    public void Sample_recorder_writes_a_csv_the_trainer_reads_back()
    {
        var path = Path.Combine(Path.GetTempPath(), $"edgeai-samples-{Guid.NewGuid():N}.csv");
        try
        {
            using (var recorder = new SampleRecorder(path, NullLogger.Instance))
            {
                for (var i = 0; i < 3; i++)
                {
                    recorder.Append(new SensorSample(DateTimeOffset.UtcNow, new Dictionary<string, double> { ["a"] = i, ["b"] = i * 0.5 }));
                }

                Assert.Equal(3, recorder.Rows);
            }

            var (features, rows) = AutoencoderTrainer.ReadCsv(path);
            Assert.Equal(["a", "b"], features);
            Assert.Equal(3, rows.Count);
            Assert.Equal(1.0, rows[2][1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_model_trained_on_real_looking_samples_scores_normal_input_low_and_a_load_spike_high()
    {
        // 1200 samples of a quiet laptop: correlated CPU/network, nearly constant disk and memory.
        var rnd = new Random(7);
        var rows = new List<double[]>();
        for (var i = 0; i < 1200; i++)
        {
            var load = 5 + (3 * Math.Sin(i / 50.0)) + Gauss(rnd, 1.5);
            rows.Add([load, load * 0.3 + Gauss(rnd, 0.3), 55 + Gauss(rnd, 0.4), 7000 + Gauss(rnd, 40), 61.2, 40 + (10 * load) + Gauss(rnd, 20),
                20 + (4 * load) + Gauss(rnd, 8), 30 + Gauss(rnd, 6), 25 + Gauss(rnd, 5), 240 + Gauss(rnd, 2), 0.5 + Gauss(rnd, 0.2), 90 + Gauss(rnd, 1)]);
        }

        var (weights, report) = AutoencoderTrainer.Train(rows, 12);
        Assert.InRange(report.Components, 1, 6);
        Assert.True(report.ExplainedVariance > 0.5, $"explained {report.ExplainedVariance}");
        Assert.True(report.ScoreP99 < 2, $"p99 {report.ScoreP99}");

        var onnx = new OnnxModelBuilder { Weights = weights }.Build();
        var dir = Path.Combine(Path.GetTempPath(), $"edgeai-trained-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "model"));
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(dir, "model", "model.onnx"), onnx);
            using var kit = new AgentTestKit();
            var manifest = kit.BuildPackage().Manifest with
            {
                Inputs = [new TensorSpec("input", "float32", [-1, 12])],
                Files = [new ManifestFile("model/model.onnx", Sha256Hex.Compute(onnx), onnx.Length)],
            };
            using var runtime = new OnnxInProcessRuntime();
            await runtime.LoadAsync(dir, manifest, CancellationToken.None);

            var normal = await runtime.InferAsync(rows[10].Select(v => (float)v).ToArray(), [1, 12], CancellationToken.None);
            var spike = rows[10].ToArray();
            spike[0] = 95; // cpu_pct
            spike[1] = 40; // cpu_kernel_pct
            spike[9] = 290; // process_count
            var anomalous = await runtime.InferAsync(spike.Select(v => (float)v).ToArray(), [1, 12], CancellationToken.None);

            Assert.True(normal.Values[0] < report.SuggestedThreshold, $"normal {normal.Values[0]} vs threshold {report.SuggestedThreshold}");
            Assert.True(anomalous.Values[0] > report.SuggestedThreshold * 3, $"spike {anomalous.Values[0]} vs threshold {report.SuggestedThreshold}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static double Gauss(Random rnd, double std) => std * Math.Sqrt(-2.0 * Math.Log(1.0 - rnd.NextDouble())) * Math.Cos(2.0 * Math.PI * rnd.NextDouble());
}
