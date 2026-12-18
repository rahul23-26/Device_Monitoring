using System.Diagnostics;
using System.Runtime.InteropServices;
using EdgeAI.Shared.Manifest;
using Microsoft.ML.OnnxRuntime;

namespace EdgeAI.EdgeAgent.Inference;

/// <summary>ONNX Runtime in-process (CPU). One session per loaded model; thread count from configuration.</summary>
public sealed class OnnxInProcessRuntime(int threads = 2) : IInferenceRuntime
{
    private InferenceSession? _session;
    private string _inputName = "input";
    private string _outputName = "output";

    public string Name => "onnxruntime";

    /// <summary>The runtime this agent carries, asked from the library itself. Null when the library cannot be loaded: then nothing is claimed.</summary>
    public static EdgeAI.Shared.Agent.RuntimeInfo? Describe()
    {
        try
        {
            var environment = OrtEnv.Instance();
            return new EdgeAI.Shared.Agent.RuntimeInfo("onnxruntime", environment.GetVersionString(), environment.GetAvailableProviders());
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or TypeInitializationException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
    }
    public bool IsLoaded => _session is not null;

    public Task LoadAsync(string modelDirectory, PackageManifest manifest, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var file = manifest.Files.FirstOrDefault(f => f.Path.StartsWith(PackageManifest.ModelDirectory + "/", StringComparison.Ordinal))
                   ?? throw new InferenceException("model_missing", "Manifest lists no model file.");
        var path = Path.Combine(modelDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar));
        Unload();
        try
        {
            using var options = new SessionOptions
            {
                IntraOpNumThreads = Math.Max(1, threads),
                InterOpNumThreads = 1,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_WARNING,
            };
            _session = new InferenceSession(path, options);
        }
        catch (OnnxRuntimeException ex)
        {
            throw new InferenceException("model_load_failed", "ONNX Runtime could not load the model: " + ex.Message, ex);
        }

        _inputName = manifest.Inputs.Count > 0 ? manifest.Inputs[0].Name : _session.InputNames[0];
        _outputName = manifest.Outputs.Count > 0 ? manifest.Outputs[0].Name : _session.OutputNames[0];
        if (!_session.InputNames.Contains(_inputName) || !_session.OutputNames.Contains(_outputName))
        {
            var detail = $"manifest expects {_inputName} -> {_outputName}; model has inputs [{string.Join(", ", _session.InputNames)}] outputs [{string.Join(", ", _session.OutputNames)}]";
            Unload();
            throw new InferenceException("spec_mismatch", "Model tensors do not match the manifest: " + detail);
        }

        return Task.CompletedTask;
    }

    public Task<InferenceOutput> InferAsync(ReadOnlyMemory<float> input, int[] shape, CancellationToken ct)
    {
        var session = _session ?? throw new InferenceException("not_loaded", "No model loaded.");
        ArgumentNullException.ThrowIfNull(shape);
        var sw = Stopwatch.StartNew();
        try
        {
            using var tensor = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, MemoryMarshal.AsMemory(input), shape.Select(d => (long)d).ToArray());
            using var runOptions = new RunOptions();
            using var results = session.Run(runOptions, new Dictionary<string, OrtValue> { [_inputName] = tensor }, [_outputName]);
            var output = results[0];
            var outShape = output.GetTensorTypeAndShape().Shape.Select(d => (int)d).ToArray();
            var values = output.GetTensorDataAsSpan<float>().ToArray();
            return Task.FromResult(new InferenceOutput(values, outShape, sw.Elapsed.TotalMilliseconds));
        }
        catch (OnnxRuntimeException ex)
        {
            throw new InferenceException("inference_failed", ex.Message, ex);
        }
    }

    public void Unload()
    {
        _session?.Dispose();
        _session = null;
    }

    public void Dispose() => Unload();
}
