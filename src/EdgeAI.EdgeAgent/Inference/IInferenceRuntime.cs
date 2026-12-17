using EdgeAI.Shared.Manifest;

namespace EdgeAI.EdgeAgent.Inference;

public sealed record InferenceOutput(float[] Values, int[] Shape, double LatencyMs);

/// <summary>Executes a loaded model. ONNX runs in-process; TFLite goes through the local Python runtime over loopback HTTP.</summary>
public interface IInferenceRuntime : IDisposable
{
    string Name { get; }
    bool IsLoaded { get; }
    Task LoadAsync(string modelDirectory, PackageManifest manifest, CancellationToken ct);
    Task<InferenceOutput> InferAsync(ReadOnlyMemory<float> input, int[] shape, CancellationToken ct);
    void Unload();
}

public sealed class InferenceException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}
