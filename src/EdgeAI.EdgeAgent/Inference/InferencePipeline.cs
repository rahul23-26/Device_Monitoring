using System.Text.Json;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Inference;

/// <summary>
/// Sensor samples -> feature vector (manifest order) -> runtime -> anomaly score -> window aggregation ->
/// durable buffer. Reloads the runtime whenever the active model changes (install or rollback) and keeps
/// running without a model (counting nothing) until one is deployed.
/// </summary>
public sealed class InferencePipeline(
    Func<IInferenceRuntime> runtimeFactory,
    Func<ISensorSource> sensorFactory,
    ModelStore store,
    AgentState state,
    SqliteBuffer buffer,
    FaultInjection faults,
    IOptions<AgentOptions> options,
    ILogger<InferencePipeline> logger)
{
    private readonly Random _faultRandom = new(99);
    private PackageManifest? _loadedManifest;
    private string[] _featureOrder = [];
    private int[] _inputShape = [1, 1];

    public long TotalInferences { get; private set; }

    public long TotalWindows { get; private set; }

    public async Task RunAsync(CancellationToken ct)
    {
        using var runtime = runtimeFactory();
        var reload = true;
        state.ActiveModelChanged += _ => reload = true;

        WindowAggregator? window = null;
        await using var sensors = sensorFactory();
        using var recorder = string.IsNullOrWhiteSpace(options.Value.SampleLogFile) ? null : new SampleRecorder(options.Value.SampleLogFile, logger);
        await foreach (var sample in sensors.ReadAsync(ct))
        {
            recorder?.Append(sample);
            if (reload)
            {
                reload = false;
                window = null;
                await LoadActiveAsync(runtime, ct);
            }

            var manifest = _loadedManifest;
            if (manifest is null || !runtime.IsLoaded)
            {
                continue;
            }

            var config = state.Configuration;
            var now = DateTimeOffset.UtcNow;
            if (window is not null && (now - window.WindowStart).TotalSeconds >= config.WindowSeconds)
            {
                Flush(window, now);
                window = null;
            }

            window ??= new WindowAggregator(manifest.VersionId, now, manifest.BaselineStats);
            var rawBytes = JsonSerializer.SerializeToUtf8Bytes(sample, AgentJsonContext.Default.SensorSample).LongLength;
            TotalInferences++;

            var simulatedErrorRate = faults.Snapshot.InferenceErrorRate;
            if (simulatedErrorRate > 0 && _faultRandom.NextDouble() < simulatedErrorRate)
            {
                window.RecordFailure("simulated_fault", "Injected inference failure (demo switch).", rawBytes);
                continue;
            }

            try
            {
                var input = BuildInput(sample);
                var output = await runtime.InferAsync(input, _inputShape, ct);
                var score = output.Values.Length > 0 ? output.Values[0] : double.NaN;
                if (!double.IsFinite(score))
                {
                    window.RecordFailure("non_finite_output", "Model returned a non-finite score.", rawBytes);
                    continue;
                }

                window.RecordSuccess(sample, output.LatencyMs, score, score > config.AnomalyThreshold, rawBytes);
            }
            catch (InferenceException ex)
            {
                window.RecordFailure(ex.Code, ex.Message, rawBytes);
            }
        }
    }

    private async Task LoadActiveAsync(IInferenceRuntime runtime, CancellationToken ct)
    {
        var manifest = state.CurrentManifest;
        _loadedManifest = null;
        if (manifest is null)
        {
            runtime.Unload();
            logger.LogInformation("No active model; inference idle until a deployment arrives");
            return;
        }

        try
        {
            await runtime.LoadAsync(store.VersionDirectory(manifest.VersionId), manifest, ct);
            var width = manifest.Inputs[0].Shape.Count == 2 ? manifest.Inputs[0].Shape[1] : manifest.Inputs[0].Shape[^1];
            _inputShape = manifest.Inputs[0].Shape.Select(d => d == -1 ? 1 : d).ToArray();
            // Features in ordinal order of their names: the platform's evaluation and the trainer use the same order (the manifest's
            // dictionary order is not reliable: the database stores it as jsonb, which reorders keys).
            _featureOrder = manifest.BaselineStats is { } baseline && baseline.Count == width ? [.. baseline.Keys.Order(StringComparer.Ordinal)] : [];
            _loadedManifest = manifest;
            logger.LogInformation("Inference runtime {Runtime} loaded {Model} {Version} (input width {Width})", runtime.Name, manifest.ModelName, manifest.Version, width);
        }
        catch (InferenceException ex)
        {
            logger.LogError("Could not load active model {Version}: {Code} {Message}", manifest.Version, ex.Code, ex.Message);
        }
    }

    /// <summary>Feature vector in ordinal order of the baseline's feature names when the baseline matches the input width, otherwise of the sample's.</summary>
    internal float[] BuildInput(SensorSample sample)
    {
        var width = _inputShape.Aggregate(1, (a, b) => a * b);
        var vector = new float[width];
        var order = _featureOrder.Length == width ? _featureOrder : sample.Features.Keys.Order(StringComparer.Ordinal).ToArray();
        for (var i = 0; i < Math.Min(width, order.Length); i++)
        {
            vector[i] = sample.Features.TryGetValue(order[i], out var v) ? (float)v : 0f;
        }

        return vector;
    }

    private void Flush(WindowAggregator window, DateTimeOffset end)
    {
        if (window.Count == 0)
        {
            return;
        }

        var completed = window.Complete(end);
        buffer.Enqueue(BufferKind.InferenceWindow, completed.BatchId, JsonSerializer.SerializeToUtf8Bytes(completed, AgentJsonContext.Default.InferenceWindow));
        TotalWindows++;
        logger.LogDebug("Window {BatchId}: {Count} inferences, {Anomalies} anomalies, p95 {P95:F2} ms, raw {Raw} B -> {Up} B", completed.BatchId, completed.InferenceCount, completed.AnomalyCount, completed.LatencyP95Ms, completed.BytesRawInput, completed.BytesUploaded);
    }
}
