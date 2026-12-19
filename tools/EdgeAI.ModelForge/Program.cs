using System.Globalization;
using System.Text.Json;
using EdgeAI.Shared.Training;

// Usage: EdgeAI.ModelForge train <samples.csv> <output-directory> [--name system-health] [--version 1.0.0] [--components K] [--ignore col1,col2]
//   Trains an auto-encoder on real samples recorded by the agent (EDGEAGENT_Agent__SampleLogFile) and writes
//   <name>-<version>.onnx, baseline.json (drift reference of the same samples), specs.json (input/output specs for the upload)
//   and training-report.json (components, explained variance, score percentiles, suggested anomaly threshold).
if (args.Length > 0 && args[0].Equals("train", StringComparison.OrdinalIgnoreCase))
{
    return Train(args.Skip(1).ToArray());
}

// Usage: EdgeAI.ModelForge <output-directory>
// Writes the demo models used by documentation/architecture/08-demo-strategy.md:
//   vibration-anomaly-ae-1.0.0.onnx   healthy baseline
//   vibration-anomaly-ae-1.1.0.onnx   healthy improvement (different seed)
//   vibration-anomaly-ae-1.2.0-faulty.onnx  decoder bias 3 + gain 25 -> every sample scores >= 9: installs fine, then the canary fails on its anomaly rate
//   vibration-anomaly-ae-1.3.0-broken.onnx  decoder bias NaN -> non-finite output: fails the health check at installation
//   stage/round-NN/  pairs for a live demonstration: 2.NN.0 healthy, 2.NN.1 faulty. The platform accepts each file only once, so every
//                    rehearsal and the final run take the next round.
var output = args.Length > 0 ? args[0] : "demo-models";
Directory.CreateDirectory(output);
var models = new List<(string Name, OnnxModelBuilder Builder)>
{
    ("vibration-anomaly-ae-1.0.0.onnx", new OnnxModelBuilder { Seed = 42 }),
    ("vibration-anomaly-ae-1.1.0.onnx", new OnnxModelBuilder { Seed = 7 }),
    ("vibration-anomaly-ae-1.2.0-faulty.onnx", new OnnxModelBuilder { Seed = 42, DecoderGain = 25f, DecoderBias = 3f }),
    ("vibration-anomaly-ae-1.3.0-broken.onnx", new OnnxModelBuilder { Seed = 42, DecoderBias = float.NaN }),
};
for (var round = 1; round <= 12; round++)
{
    Directory.CreateDirectory(Path.Combine(output, "stage", $"round-{round:00}"));
    models.Add((Path.Combine("stage", $"round-{round:00}", $"vibration-anomaly-ae-2.{round}.0.onnx"), new OnnxModelBuilder { Seed = 100 + round }));
    models.Add((Path.Combine("stage", $"round-{round:00}", $"vibration-anomaly-ae-2.{round}.1-faulty.onnx"), new OnnxModelBuilder { Seed = 100 + round, DecoderGain = 25f, DecoderBias = 3f }));
}

foreach (var (name, builder) in models)
{
    var path = Path.Combine(output, name);
    File.WriteAllBytes(path, builder.Build());
    Console.WriteLine($"{path} ({new FileInfo(path).Length} bytes)");
}

// Training-data statistics for drift detection: the signal the simulated gateways produce in normal operation.
string[] features =
[
    "temperature", "vibration_x", "vibration_y", "vibration_z", "pressure", "current", "rpm", "humidity",
    "vib_rms", "vib_peak", "vib_kurtosis", "bearing_temp", "oil_pressure", "flow_rate", "torque", "noise_db",
];
var baselinePath = Path.Combine(output, "baseline.json");
File.WriteAllText(baselinePath, System.Text.Json.JsonSerializer.Serialize(SensorBaseline.Create(features), System.Text.Json.JsonSerializerOptions.Web));
Console.WriteLine(baselinePath);
return 0;

static int Train(string[] a)
{
    if (a.Length < 2)
    {
        Console.Error.WriteLine("Usage: edgeai-modelforge train <samples.csv> <output-directory> [--name system-health] [--version 1.0.0] [--components K] [--ignore col1,col2]");
        return 2;
    }

    var name = Option(a, "--name") ?? "system-health";
    var version = Option(a, "--version") ?? "1.0.0";
    var components = Option(a, "--components") is { } k ? int.Parse(k, CultureInfo.InvariantCulture) : (int?)null;
    var ignore = (Option(a, "--ignore") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
    var (features, rows) = AutoencoderTrainer.ReadCsv(a[0], ignore);
    Console.WriteLine($"{rows.Count} samples, {features.Length} features: {string.Join(", ", features)}");
    var (weights, report) = AutoencoderTrainer.Train(rows, features.Length, components);
    Directory.CreateDirectory(a[1]);
    var onnx = Path.Combine(a[1], $"{name}-{version}.onnx");
    File.WriteAllBytes(onnx, new OnnxModelBuilder { Weights = weights, ProducerName = "edgeai-modelforge-train" }.Build());
    var json = new JsonSerializerOptions(JsonSerializerOptions.Web) { WriteIndented = true };
    File.WriteAllText(Path.Combine(a[1], "baseline.json"), JsonSerializer.Serialize(SensorBaseline.FromSamples(features, rows), JsonSerializerOptions.Web));
    File.WriteAllText(Path.Combine(a[1], "specs.json"), JsonSerializer.Serialize(new
    {
        inputSpec = new[] { new { name = "input", dtype = "float32", shape = new[] { -1, features.Length } } },
        outputSpec = new[] { new { name = "reconstruction_error", dtype = "float32", shape = new[] { -1, 1 } } },
        features,
    }, json));
    File.WriteAllText(Path.Combine(a[1], "training-report.json"), JsonSerializer.Serialize(report, json));
    Console.WriteLine($"{onnx} ({new FileInfo(onnx).Length} bytes)");
    Console.WriteLine($"components {report.Components} of {report.Features} explain {report.ExplainedVariance:P1} of the variance; " +
                      $"training score mean {report.ScoreMean}, p95 {report.ScoreP95}, p99 {report.ScoreP99}, max {report.ScoreMax}; suggested anomaly threshold {report.SuggestedThreshold}");
    return 0;
}

static string? Option(string[] a, string flag)
{
    var i = Array.IndexOf(a, flag);
    return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
}
