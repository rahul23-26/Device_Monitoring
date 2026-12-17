using EdgeAI.ModelForge;

// Usage: EdgeAI.ModelForge <output-directory>
// Writes the demo models used by documentation/architecture/08-demo-strategy.md:
//   vibration-anomaly-ae-1.0.0.onnx   healthy baseline
//   vibration-anomaly-ae-1.1.0.onnx   healthy improvement (different seed)
//   vibration-anomaly-ae-1.2.0-faulty.onnx  decoder bias 3 + gain 25 -> every sample scores >= 9: installs fine, then the canary fails on its anomaly rate
//   vibration-anomaly-ae-1.3.0-broken.onnx  decoder bias NaN -> non-finite output: fails the health check at installation
var output = args.Length > 0 ? args[0] : "demo-models";
Directory.CreateDirectory(output);
var models = new (string Name, OnnxModelBuilder Builder)[]
{
    ("vibration-anomaly-ae-1.0.0.onnx", new OnnxModelBuilder { Seed = 42 }),
    ("vibration-anomaly-ae-1.1.0.onnx", new OnnxModelBuilder { Seed = 7 }),
    ("vibration-anomaly-ae-1.2.0-faulty.onnx", new OnnxModelBuilder { Seed = 42, DecoderGain = 25f, DecoderBias = 3f }),
    ("vibration-anomaly-ae-1.3.0-broken.onnx", new OnnxModelBuilder { Seed = 42, DecoderBias = float.NaN }),
};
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
