using System.Globalization;
using System.Net;
using System.Text.Json;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Inference;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Manifest;
using EdgeAI.Shared.Training;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Training;

/// <summary>
/// Trains a model of this device's own readings without anyone asking: once <see cref="AgentOptions.TrainingMinSamples"/> readings are
/// kept, and again after every <see cref="AgentOptions.TrainingRetrainSamples"/> new ones (or when the device delivers other readings).
/// The newest fifth of the readings is held out; the new model and the model in use are both tested on it. A new model that passes and
/// beats the one in use goes to the platform as ONNX, which signs and tests it as a new version and rolls it out to this device (with
/// automatic rollback); the agent then runs it like any other model. Every run, also one that keeps the model in use, is reported.
/// </summary>
public sealed class AutoTrainer(
    ReadingLog log,
    PlatformApiClient api,
    Func<IInferenceRuntime> runtimeFactory,
    ModelStore store,
    AgentState state,
    FaultInjection faults,
    IOptions<AgentOptions> options,
    TimeProvider clock,
    ILogger<AutoTrainer> logger)
{
    public const int KeepModels = 5;
    public static readonly TimeSpan RetryReport = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan NotSupported = TimeSpan.FromMinutes(30);

    private TimeSpan _retry = RetryReport;
    private bool _toldNotSupported;

    private string StateFile => Path.Combine(log.Directory, "last-training.txt");
    private string PendingFile => Path.Combine(log.Directory, "pending-run.json");
    private string ModelsDirectory => Path.Combine(log.Directory, "models");

    private TrainingSettings Settings => TrainingSettings.Default with
    {
        MaxFalseAlarmRate = Math.Clamp(options.Value.TrainingMaxFalseAlarmRate, 0.0001, 0.5),
        MaxSamples = Math.Max(ModelTraining.MinimumSamples, options.Value.TrainingKeepDays * 86_400 / Math.Max(1, options.Value.TrainingReadingSeconds)),
    };

    public async Task RunAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!o.Training)
        {
            logger.LogInformation("Automatic training is off on this device (Agent:Training is false)");
            return;
        }

        logger.LogInformation("Automatic training on: a model of this device's readings after {Min} readings, again after {Retrain} new ones, or after {Retry} when a training gave no model (checked every {Minutes} min)",
            o.TrainingMinSamples, o.TrainingRetrainSamples, Math.Min(o.TrainingRetrySamples, o.TrainingRetrainSamples), o.TrainingCheckMinutes);
        var every = TimeSpan.FromMinutes(Math.Max(1, o.TrainingCheckMinutes));
        var wait = TimeSpan.FromMinutes(1);
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(wait, ct);
            wait = every;
            if (!await SendPendingAsync(ct))
            {
                wait = _retry;
                continue;
            }

            try
            {
                if (await CheckAsync(ct) is not null && !await SendPendingAsync(ct))
                {
                    wait = _retry;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Automatic training failed");
            }
        }
    }

    /// <summary>Why the next training waits, or null when it is due: too few readings, or too few new ones since the last.</summary>
    public string? NotDue(ReadingSet readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var o = options.Value;
        var min = Math.Max(ModelTraining.MinimumSamples, o.TrainingMinSamples);
        if (readings.Count < min)
        {
            return $"{readings.Count} of {min} readings";
        }

        var (lastReading, schemaKey, outcome) = ReadState();
        if (lastReading is null || schemaKey != ModelTraining.SchemaKey(readings.Features))
        {
            return null;
        }

        // A training that gave no model is tried again soon: what it lacked are older readings of what the device does now.
        var gaveNoModel = GaveNoModel(outcome);
        var wanted = Math.Max(1, gaveNoModel ? Math.Min(o.TrainingRetrySamples, o.TrainingRetrainSamples) : o.TrainingRetrainSamples);
        var fresh = readings.Times.Count(t => t > lastReading.Value);
        return fresh < wanted ? $"{fresh} of {wanted} new readings since the last training{(gaveNoModel ? ", which gave no model" : "")}" : null;
    }

    private static bool GaveNoModel(string? outcome) => outcome is AgentTrainingOutcomes.Rejected or AgentTrainingOutcomes.Failed;

    /// <summary>Trains when it is due; returns the report (also kept until the platform has it), or null when nothing was due.</summary>
    public async Task<AgentTrainingRun?> CheckAsync(CancellationToken ct)
    {
        var readings = log.ReadAll();
        if (NotDue(readings) is { } why)
        {
            logger.LogDebug("No training yet: {Reason}", why);
            return null;
        }

        var run = await TrainAsync(readings, ct);
        SavePending(run);
        WriteState(readings.Times[^1], ModelTraining.SchemaKey(readings.Features), run.Outcome);
        if (GaveNoModel(run.Outcome))
        {
            var o = options.Value;
            logger.LogInformation("No model from this training; the next one follows after {Count} new readings", Math.Max(1, Math.Min(o.TrainingRetrySamples, o.TrainingRetrainSamples)));
        }

        return run;
    }

    /// <summary>One training run on the given readings: train, test the new model and the one in use on the newest readings, decide.</summary>
    public async Task<AgentTrainingRun> TrainAsync(ReadingSet readings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var runId = Guid.CreateVersion7();
        var started = clock.GetUtcNow();
        var settings = Settings;
        var used = Math.Min(readings.Count, settings.MaxSamples);
        logger.LogInformation("Training a model of this device's {Count} newest readings ({Features} features)", used, readings.Features.Count);

        TrainingOutcome outcome;
        try
        {
            outcome = await Task.Run(() => ModelTraining.TrainAndTest(readings.Features, readings.Rows, settings), ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            logger.LogWarning("Training failed: {Error}", ex.Message);
            return new AgentTrainingRun(runId, started, clock.GetUtcNow(), AgentTrainingOutcomes.Failed, ex.Message, readings.Features, used, 0, 0);
        }

        var holdout = readings.Rows.Skip(readings.Count - outcome.Holdout.Samples).ToList();
        var manifest = state.CurrentManifest;
        var (current, currentNote) = await TestCurrentAsync(manifest, readings.Features, holdout, ct);
        var (replace, reason) = ModelTraining.Compare(outcome.Holdout, current, settings);
        if (currentNote is not null && replace && current is null)
        {
            reason = currentNote;
        }

        var result = !ModelTraining.Passes(outcome.Holdout, settings) ? AgentTrainingOutcomes.Rejected
            : replace ? AgentTrainingOutcomes.Candidate
            : AgentTrainingOutcomes.Kept;
        var candidate = result == AgentTrainingOutcomes.Candidate;
        if (candidate)
        {
            KeepModel(runId, outcome.Onnx);
        }

        logger.LogInformation("Training {Outcome}: {Reason} (new model {Rate:P1} false alarms on {Holdout} newest readings, threshold {Threshold:F3})",
            result, reason, outcome.Holdout.FalseAlarmRate, outcome.Holdout.Samples, outcome.Holdout.Threshold);
        return new AgentTrainingRun(runId, started, clock.GetUtcNow(), result, reason, readings.Features, used, outcome.TrainingSamples, outcome.Holdout.Samples,
            outcome.Report.Components, outcome.Report.ExplainedVariance, outcome.Holdout.Threshold, outcome.Holdout.FalseAlarmRate, current?.FalseAlarmRate,
            manifest?.Version,
            candidate ? outcome.Baseline.ToDictionary(p => p.Key, p => new FeatureBaseline(p.Value.Mean, p.Value.Std, p.Value.Min, p.Value.Max, p.Value.HistogramEdges, p.Value.HistogramCounts)) : null,
            candidate ? Convert.ToBase64String(outcome.Onnx) : null);
    }

    /// <summary>
    /// The model in use, tested on the same newest readings with the threshold it runs with. Null (with the reason) when no model runs or
    /// it needs readings this device does not keep: then any new model that passes its test replaces it.
    /// </summary>
    private async Task<(HoldoutResult? Result, string? Note)> TestCurrentAsync(PackageManifest? manifest, IReadOnlyList<string> features, List<double[]> holdout, CancellationToken ct)
    {
        if (manifest is null)
        {
            return (null, "no model runs on this device yet");
        }

        if (manifest.Inputs.Count == 0)
        {
            return (null, "the model in use has no input description");
        }

        var shape = manifest.Inputs[0].Shape;
        var width = shape.Count == 2 ? shape[1] : shape[^1];
        var wanted = manifest.BaselineStats is { } baseline && baseline.Count == width ? baseline.Keys.Order(StringComparer.Ordinal).ToList() : null;
        if (wanted is null)
        {
            return (null, $"the model in use ({manifest.ModelName} {manifest.Version}) does not name its readings");
        }

        if (wanted.FirstOrDefault(w => !features.Contains(w, StringComparer.Ordinal)) is { } missing)
        {
            return (null, $"the model in use ({manifest.ModelName} {manifest.Version}) needs '{missing}', which this device does not deliver");
        }

        var rows = ModelTraining.Project(features, holdout, wanted);
        var threshold = manifest.AnomalyThreshold ?? state.Configuration.AnomalyThreshold;
        try
        {
            using var runtime = runtimeFactory();
            await runtime.LoadAsync(store.VersionDirectory(manifest.VersionId), manifest, ct);
            var inputShape = shape.Select(d => d == -1 ? 1 : d).ToArray();
            var scores = new Dictionary<double[], double>(ReferenceEqualityComparer.Instance);
            foreach (var row in rows)
            {
                var input = new float[width];
                for (var i = 0; i < width; i++)
                {
                    input[i] = (float)row[i];
                }

                var output = await runtime.InferAsync(input, inputShape, ct);
                scores[row] = output.Values.Length > 0 ? output.Values[0] : double.NaN;
            }

            return (ModelTraining.Evaluate(row => scores[row], rows, threshold), null);
        }
        catch (InferenceException ex)
        {
            logger.LogWarning("The model in use could not be tested on the newest readings: {Code} {Error}", ex.Code, ex.Message);
            return (null, $"the model in use could not be run on the newest readings ({ex.Code})");
        }
    }

    /// <summary>Sends the kept report; true when there is none left (sent, or refused for good).</summary>
    public async Task<bool> SendPendingAsync(CancellationToken ct)
    {
        var run = ReadPending();
        if (run is null)
        {
            return true;
        }

        if (faults.Disconnected)
        {
            return false;
        }

        try
        {
            var status = await api.ReportTrainingRunAsync(run, ct);
            logger.LogInformation("Training run {RunId} ({Outcome}) reported to the platform: {Status}", run.RunId, run.Outcome, status);
            DeletePending();
            return true;
        }
        catch (PlatformApiException ex) when (ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge)
        {
            logger.LogWarning("The platform refused training run {RunId}: {Error}", run.RunId, ex.Message);
            DeletePending();
            return true;
        }
        catch (PlatformApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            if (!_toldNotSupported)
            {
                _toldNotSupported = true;
                logger.LogWarning("The platform does not take training results yet (older version); the result of run {RunId} is kept and offered again every {Minutes} minutes", run.RunId, NotSupported.TotalMinutes);
            }

            _retry = NotSupported;
            return false;
        }
        catch (Exception ex) when (ex is PlatformApiException or HttpRequestException or IOException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug("Training result not sent ({Error}); trying again later", ex.Message);
            _retry = RetryReport;
            return false;
        }
    }

    private void KeepModel(Guid runId, byte[] onnx)
    {
        try
        {
            Directory.CreateDirectory(ModelsDirectory);
            File.WriteAllBytes(Path.Combine(ModelsDirectory, $"{runId:N}.onnx"), onnx);
            foreach (var old in Directory.EnumerateFiles(ModelsDirectory, "*.onnx").Order(StringComparer.Ordinal).SkipLast(KeepModels))
            {
                File.Delete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("Cannot keep the trained model on the device: {Error}", ex.Message);
        }
    }

    /// <summary>The last training: its newest reading, the readings it used and how it ended (no third line: written before 0.3.1, a model).</summary>
    private (DateTimeOffset? LastReading, string? SchemaKey, string? Outcome) ReadState()
    {
        try
        {
            if (!File.Exists(StateFile))
            {
                return (null, null, null);
            }

            var lines = File.ReadAllLines(StateFile);
            return lines.Length >= 2 && DateTimeOffset.TryParse(lines[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
                ? (ts, lines[1].Trim(), lines.Length >= 3 ? lines[2].Trim() : null)
                : (null, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, null, null);
        }
    }

    private void WriteState(DateTimeOffset lastReading, string schemaKey, string outcome) =>
        WriteAtomic(StateFile, lastReading.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) + "\n" + schemaKey + "\n" + outcome + "\n");

    private AgentTrainingRun? ReadPending()
    {
        try
        {
            return File.Exists(PendingFile) ? JsonSerializer.Deserialize(File.ReadAllText(PendingFile), AgentJsonContext.Default.AgentTrainingRun) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("The kept training result cannot be read ({Error}); it is dropped", ex.Message);
            DeletePending();
            return null;
        }
    }

    private void SavePending(AgentTrainingRun run) => WriteAtomic(PendingFile, JsonSerializer.Serialize(run, AgentJsonContext.Default.AgentTrainingRun));

    private void DeletePending()
    {
        try
        {
            File.Delete(PendingFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("Cannot delete {File}: {Error}", PendingFile, ex.Message);
        }
    }

    private void WriteAtomic(string file, string text)
    {
        Directory.CreateDirectory(log.Directory);
        var temp = file + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, file, overwrite: true);
    }
}
