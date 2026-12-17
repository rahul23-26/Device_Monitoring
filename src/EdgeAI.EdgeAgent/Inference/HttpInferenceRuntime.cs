using System.Diagnostics;
using System.Net.Http.Json;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;

namespace EdgeAI.EdgeAgent.Inference;

/// <summary>Delegates to the local Python inference service (ai-services/model-inference) on loopback: used for TFLite.</summary>
public sealed class HttpInferenceRuntime(Uri baseUrl, int threads = 2) : IInferenceRuntime
{
    private readonly HttpClient _client = new() { BaseAddress = baseUrl, Timeout = TimeSpan.FromSeconds(30) };
    private bool _loaded;

    public string Name => "local-http";
    public bool IsLoaded => _loaded;

    public async Task LoadAsync(string modelDirectory, PackageManifest manifest, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var file = manifest.Files.FirstOrDefault(f => f.Path.StartsWith(PackageManifest.ModelDirectory + "/", StringComparison.Ordinal))
                   ?? throw new InferenceException("model_missing", "Manifest lists no model file.");
        var path = Path.GetFullPath(Path.Combine(modelDirectory, file.Path.Replace('/', Path.DirectorySeparatorChar)));
        try
        {
            using var response = await _client.PostAsJsonAsync("load", new LocalInferLoadRequest(path, manifest.Format, threads), AgentJsonContext.Default.LocalInferLoadRequest, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new InferenceException("model_load_failed", $"Local runtime refused the model: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}");
            }
        }
        catch (HttpRequestException ex)
        {
            throw new InferenceException("runtime_unavailable", "Local inference runtime is not reachable: " + ex.Message, ex);
        }

        _loaded = true;
    }

    public async Task<InferenceOutput> InferAsync(ReadOnlyMemory<float> input, int[] shape, CancellationToken ct)
    {
        if (!_loaded)
        {
            throw new InferenceException("not_loaded", "No model loaded.");
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var response = await _client.PostAsJsonAsync("infer", new LocalInferRequest(input.ToArray(), shape), AgentJsonContext.Default.LocalInferRequest, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new InferenceException("inference_failed", $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}");
            }

            var result = (await response.Content.ReadFromJsonAsync(AgentJsonContext.Default.LocalInferResponse, ct))!;
            return new InferenceOutput([.. result.Output], [.. result.Shape], sw.Elapsed.TotalMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            throw new InferenceException("runtime_unavailable", ex.Message, ex);
        }
    }

    public void Unload() => _loaded = false;

    public void Dispose() => _client.Dispose();
}
