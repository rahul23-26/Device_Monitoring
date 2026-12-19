using System.Text.Json;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Sensors;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.EdgeAgent.Telemetry;
using EdgeAI.EdgeAgent.Training;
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
    ILogger<InferencePipeline> logger,
    ReadingLog? readings = null)
{
    private readonly Random _faultRandom = new(99);
    private volatile bool _reload;
    private PackageManifest? _loadedManifest;
    private string[] _featureOrder = [];
    private int[] _inputShape = [1, 1];

    public long TotalInferences { get; private set; }

    public long TotalWindows { get; private set; }

    public async Task RunAsync(CancellationToken ct)
    {
        using var runtime = runtimeFactory();
        using var recorder = string.IsNullOrWhiteSpace(options.Value.SampleLogFile) ? null : new SampleRecorder(options.Value.SampleLogFile, logger);
        _reload = true;
        state.ActiveModelChanged += _ => _reload = true;

        while (true)
        {
            using var reopen = CancellationTokenSource.CreateLinkedTokenSource(ct);
            void Reopen()
            {
                try
                {
                    reopen.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // the source is being opened again already
                }
            }

            state.SensorSettingsChanged += Reopen;
            try
            {
                await RunSourceAsync(runtime, recorder, reopen.Token, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // another source was configured
            }
            finally
            {
                state.SensorSettingsChanged -= Reopen;
            }

            if (!reopen.IsCancellationRequested)
            {
                return; // the source has ended by itself
            }

            ct.ThrowIfCancellationRequested();
            logger.LogInformation("Sensor settings changed; opening the source again");
        }
    }

    /// <summary>Reads one source until it ends or <paramref name="reading"/> is cancelled; <paramref name="ct"/> is the life of the agent.</summary>
    private async Task RunSourceAsync(IInferenceRuntime runtime, SampleRecorder? recorder, CancellationToken reading, CancellationToken ct)
    {
        WindowAggregator? window = null;
        await using var sensors = sensorFactory();
        logger.LogInformation("Reading sensor source '{Source}'", sensors.Name);
        try
        {
            await foreach (var sample in sensors.ReadAsync(reading))
            {
                recorder?.Append(sample);
                readings?.Append(sample);
                if (_reload)
                {
                    _reload = false;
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

                window ??= new WindowAggregator(manifest.VersionId, now, manifest.BaselineStats, sensors.Name);
                if (faults.Snapshot.ChangesInference)
                {
                    window.MarkSimulated();
                }

                var rawBytes = JsonSerializer.SerializeToUtf8Bytes(sample, AgentJsonContext.Default.SensorSample).LongLength;
                TotalInferences++;

                var simulatedErrorRate = faults.Snapshot.InferenceErrorRate;
                if (simulatedErrorRate > 0 && _faultRandom.NextDouble() < simulatedErrorRate)
                {
                    window.RecordFailure("simulated_fault", "Injected inference failure (demo switch).", rawBytes);
                    continue;
                }

                if (MissingFeature(sample) is { } missing)
                {
                    // A zero in its place would look like a measurement.
                    window.RecordFailure("missing_feature", $"The sensors do not deliver '{missing}', which the model needs.", rawBytes);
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

                    // A model that was tested with its own threshold (automatic training) is judged by it, not by the device setting.
                    window.RecordSuccess(sample, output.LatencyMs, score, score > (manifest.AnomalyThreshold ?? config.AnomalyThreshold), rawBytes);
                }
                catch (InferenceException ex)
                {
                    window.RecordFailure(ex.Code, ex.Message, rawBytes);
                }
            }
        }
        finally
        {
            // The last, shorter window also counts: at a change of source and when the agent stops.
            if (window is not null)
            {
                Flush(window, DateTimeOffset.UtcNow);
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

    /// <summary>First feature of the model's baseline that the sample does not contain; null when it is complete or the model has no baseline.</summary>
    private string? MissingFeature(SensorSample sample) => _featureOrder.FirstOrDefault(name => !sample.Features.ContainsKey(name));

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
