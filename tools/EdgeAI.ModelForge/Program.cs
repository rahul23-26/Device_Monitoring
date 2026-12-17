using EdgeAI.ModelForge;

// Usage: EdgeAI.ModelForge <output-directory>
// Writes the demo models used by documentation/architecture/08-demo-strategy.md:
//   vibration-anomaly-ae-1.0.0.onnx   healthy baseline
//   vibration-anomaly-ae-1.1.0.onnx   healthy improvement (different seed)
//   vibration-anomaly-ae-1.2.0-faulty.onnx  decoder bias 3 + gain 25 -> every sample scores >= 9 (anomaly storm, triggers canary failure)
var output = args.Length > 0 ? args[0] : "demo-models";
Directory.CreateDirectory(output);
var models = new (string Name, OnnxModelBuilder Builder)[]
{
    ("vibration-anomaly-ae-1.0.0.onnx", new OnnxModelBuilder { Seed = 42 }),
    ("vibration-anomaly-ae-1.1.0.onnx", new OnnxModelBuilder { Seed = 7 }),
    ("vibration-anomaly-ae-1.2.0-faulty.onnx", new OnnxModelBuilder { Seed = 42, DecoderGain = 25f, DecoderBias = 3f }),
};
foreach (var (name, builder) in models)
{
    var path = Path.Combine(output, name);
    File.WriteAllBytes(path, builder.Build());
    Console.WriteLine($"{path} ({new FileInfo(path).Length} bytes)");
}
