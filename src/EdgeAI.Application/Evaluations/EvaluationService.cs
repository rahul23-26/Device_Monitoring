using System.Diagnostics;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.Models;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using EdgeAI.Shared.Manifest;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Evaluations;

/// <summary>Runs a model file on the server. Implemented with ONNX Runtime, the runtime of the gateways.</summary>
public interface IModelRunner
{
    /// <summary>Loads the file and returns a function from one input vector to the first output value.</summary>
    IModelSession Open(string filePath, string inputName, string outputName, IReadOnlyList<int> inputShape);
}

public interface IModelSession : IDisposable
{
    float Run(float[] input);
}

/// <summary>Raised when the runtime refuses the file or fails while running it.</summary>
public sealed class ModelRunException : Exception
{
    public ModelRunException() { }
    public ModelRunException(string message) : base(message) { }
    public ModelRunException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Scores for normal and abnormal samples separately; latency in milliseconds on the server's processor.</summary>
public sealed record EvaluationMetrics(
    double? Auc, double? Precision, double? Recall, double? F1, double? FalseAlarmRate,
    double LatencyP50Ms, double LatencyP95Ms, double LoadMs, int FailedSamples,
    double? MeanScoreNormal, double? MeanScoreAnomalous, double Threshold);

public sealed record EvaluationCheck(string Name, string Limit, string Measured, bool Passed);

public sealed record EvaluationDto(Guid Id, Guid ModelVersionId, string Version, string Dataset, int SampleCount, bool Passed, EvaluationMetrics Metrics, IReadOnlyList<EvaluationCheck> Checks, DateTimeOffset CreatedAt);

public interface IEvaluationService
{
    /// <summary>
    /// Runs the test. anomalyThreshold: the score above which a sample counts as anomalous (the device setting); default 1.0, a trained
    /// model's suggested threshold otherwise. readings: real normal readings in the model's input order (automatic training), tested in
    /// place of samples generated from the baseline, which keep each input's spread but not how the inputs move together.
    /// </summary>
    Task<EvaluationDto> RunAsync(Guid modelId, Guid versionId, CancellationToken ct, double? anomalyThreshold = null, IReadOnlyList<float[]>? readings = null);
    /// <summary>Newest result of every version of the model, for a side-by-side comparison.</summary>
    Task<IReadOnlyList<EvaluationDto>> CompareAsync(Guid modelId, CancellationToken ct);
    Task<IReadOnlyList<EvaluationDto>> HistoryAsync(Guid modelId, Guid versionId, CancellationToken ct);
}

public sealed class EvaluationService(IEdgeAiDbContext db, IObjectStorage storage, IModelRunner runner, ISystemConfigReader config, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IEvaluationService
{
    public const string BaselineDataset = "training-baseline-v1";
    public const string SmokeDataset = "random-input-v1";
    public const string ReadingsDataset = "device-readings-v1";
    /// <summary>Fewer real readings than this: the generated samples are used.</summary>
    public const int MinReadings = 200;
    private const int NormalSamples = 2000;
    private const int AnomalousSamples = 400;
    /// <summary>One at a time: an evaluation must not take the processor from device traffic.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<EvaluationDto> RunAsync(Guid modelId, Guid versionId, CancellationToken ct, double? anomalyThreshold = null, IReadOnlyList<float[]>? readings = null)
    {
        var version = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId && v.ModelId == modelId, ct) ?? throw new NotFoundException("ModelVersion", versionId);
        if (version.Format != ModelFormat.Onnx)
        {
            throw new BusinessRuleException("evaluation_unsupported_format", "The platform evaluates ONNX models. Evaluate the ONNX export of the same training run.");
        }

        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(30), ct))
        {
            throw new ConflictException("Another evaluation is running. Try again in a minute.");
        }

        var path = Path.Combine(Path.GetTempPath(), $"edgeai-eval-{Guid.NewGuid():N}.onnx");
        try
        {
            using (var stored = await storage.GetAsync(version.FileObjectKey, ct))
            await using (var file = File.Create(path))
            {
                await stored.Content.CopyToAsync(file, ct);
            }

            var limits = new Limits(
                (double)await config.GetDecimalAsync(SystemConfigKeys.EvaluationMinAuc, 0.90m, ct),
                (double)await config.GetDecimalAsync(SystemConfigKeys.EvaluationMaxFalseAlarmRate, 0.05m, ct),
                await config.GetIntAsync(SystemConfigKeys.EvaluationMaxP95LatencyMs, 100, ct));
            if (anomalyThreshold is { } t && (!double.IsFinite(t) || t <= 0))
            {
                throw new ValidationException([new FluentValidation.Results.ValidationFailure("threshold", "The anomaly threshold must be a positive number.")]);
            }

            var (dataset, samples, metrics, checks) = await Task.Run(() => Measure(path, version, limits, anomalyThreshold, readings, ct), ct);
            var evaluation = new ModelEvaluation
            {
                ModelVersionId = version.Id, Dataset = dataset, SampleCount = samples, Passed = checks.All(c => c.Passed),
                Metrics = JsonDefaults.Serialize(metrics), Checks = JsonDefaults.Serialize(checks), CreatedBy = actor.UserId, CreatedAt = clock.GetUtcNow(),
            };
            db.ModelEvaluations.Add(evaluation);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("model.evaluate", "ModelVersion", version.Id, AuditOutcome.Success, new { version.Version, evaluation.Passed, evaluation.Dataset }), ct);
            return ToDto(evaluation, version.Version);
        }
        finally
        {
            Gate.Release();
            File.Delete(path);
        }
    }

    public async Task<IReadOnlyList<EvaluationDto>> CompareAsync(Guid modelId, CancellationToken ct)
    {
        var rows = await db.ModelEvaluations.AsNoTracking().Include(e => e.ModelVersion).Where(e => e.ModelVersion.ModelId == modelId).OrderByDescending(e => e.CreatedAt).Take(500).ToListAsync(ct);
        return rows.DistinctBy(e => e.ModelVersionId).OrderByDescending(e => e.ModelVersion.CreatedAt).Select(e => ToDto(e, e.ModelVersion.Version)).ToList();
    }

    public async Task<IReadOnlyList<EvaluationDto>> HistoryAsync(Guid modelId, Guid versionId, CancellationToken ct)
    {
        var rows = await db.ModelEvaluations.AsNoTracking().Include(e => e.ModelVersion).Where(e => e.ModelVersionId == versionId && e.ModelVersion.ModelId == modelId).OrderByDescending(e => e.CreatedAt).Take(50).ToListAsync(ct);
        return rows.Select(e => ToDto(e, e.ModelVersion.Version)).ToList();
    }

    private (string Dataset, int Samples, EvaluationMetrics Metrics, List<EvaluationCheck> Checks) Measure(string path, ModelVersion version, Limits limits, double? anomalyThreshold, IReadOnlyList<float[]>? readings, CancellationToken ct)
    {
        var input = SpecParsing.ReadTensorSpecs(version.InputSpec)[0];
        var output = SpecParsing.ReadTensorSpecs(version.OutputSpec)[0];
        var shape = input.Shape.Select(d => d <= 0 ? 1 : d).ToList();
        var width = shape.Aggregate(1, (a, b) => a * b);
        var baseline = SpecParsing.ReadBaseline(version.BaselineStats);
        // Without training statistics there is no notion of "normal": only loading, speed and valid numbers are checked.
        var judged = baseline is not null && baseline.Count == width;
        var real = judged && readings is { Count: >= MinReadings } && readings.All(r => r.Length == width);
        var normal = real ? EvaluationData.Spread(readings!, NormalSamples) : judged ? EvaluationData.Normal(baseline!, NormalSamples) : EvaluationData.Random(width, NormalSamples);
        var anomalous = real ? EvaluationData.AnomalousFrom(readings!, baseline!, AnomalousSamples) : judged ? EvaluationData.Anomalous(baseline!, AnomalousSamples) : [];
        var judgedDataset = real ? ReadingsDataset : BaselineDataset;

        var watch = Stopwatch.StartNew();
        try
        {
            using var session = runner.Open(path, input.Name, output.Name, shape);
            var loadMs = watch.Elapsed.TotalMilliseconds;
            session.Run(normal[0]); // the first run also prepares memory; gateways do this in their health check
            var latencies = new List<double>(normal.Count + anomalous.Count);
            var normalScores = Score(normal);
            var anomalousScores = Score(anomalous);
            latencies.Sort();
            var failed = normal.Count + anomalous.Count - normalScores.Count - anomalousScores.Count;
            var threshold = anomalyThreshold ?? AgentConfiguration.Default.AnomalyThreshold;
            var p50 = Math.Round(Percentile(latencies, 0.50), 3);
            var p95 = Math.Round(Percentile(latencies, 0.95), 3);
            var checks = new List<EvaluationCheck>
            {
                new("Every result is a valid number", "0 failures", $"{failed} failures", failed == 0),
                new("Speed, p95", $"at most {limits.MaxP95Ms} ms", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{p95:0.###} ms"), p95 <= limits.MaxP95Ms),
            };
            if (!judged)
            {
                return (SmokeDataset, normal.Count, new EvaluationMetrics(null, null, null, null, null, p50, p95, Math.Round(loadMs, 1), failed, null, null, threshold), checks);
            }

            var truePositives = anomalousScores.Count(s => s > threshold);
            var falsePositives = normalScores.Count(s => s > threshold);
            var recall = Ratio(truePositives, anomalous.Count);
            var precision = Ratio(truePositives, truePositives + falsePositives);
            var falseAlarms = Ratio(falsePositives, normal.Count);
            var auc = EvaluationData.Auc(normalScores, anomalousScores);
            checks.Add(new("Separates faults from normal operation (AUC)", Format("at least ", limits.MinAuc), Format(string.Empty, auc), auc >= limits.MinAuc));
            checks.Add(new("False alarms in normal operation", Format("at most ", limits.MaxFalseAlarmRate), Format(string.Empty, falseAlarms), falseAlarms <= limits.MaxFalseAlarmRate));
            var metrics = new EvaluationMetrics(Math.Round(auc, 4), precision, recall, precision + recall == 0 ? 0 : Math.Round(2 * precision * recall / (precision + recall), 4), falseAlarms,
                p50, p95, Math.Round(loadMs, 1), failed, Mean(normalScores), Mean(anomalousScores), threshold);
            return (judgedDataset, normal.Count + anomalous.Count, metrics, checks);

            List<float> Score(IReadOnlyList<float[]> inputs)
            {
                var scores = new List<float>(inputs.Count);
                foreach (var sample in inputs)
                {
                    ct.ThrowIfCancellationRequested();
                    watch.Restart();
                    var score = session.Run(sample);
                    latencies.Add(watch.Elapsed.TotalMilliseconds);
                    if (float.IsFinite(score))
                    {
                        scores.Add(score);
                    }
                }

                return scores;
            }
        }
        catch (ModelRunException ex)
        {
            return (judged ? judgedDataset : SmokeDataset, 0, new EvaluationMetrics(null, null, null, null, null, 0, 0, 0, 0, null, null, 0),
                [new EvaluationCheck("The model runs", "loads and answers", ex.Message.Length > 300 ? ex.Message[..300] : ex.Message, false)]);
        }
    }

    private static string Format(string prefix, double value) => prefix + value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static double Ratio(int part, int whole) => whole == 0 ? 0 : Math.Round((double)part / whole, 4);

    private static double? Mean(List<float> values) => values.Count == 0 ? null : Math.Round(values.Average(v => (double)v), 4);

    private static double Percentile(List<double> sorted, double share) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * share) - 1)];

    private static EvaluationDto ToDto(ModelEvaluation e, string version) => new(e.Id, e.ModelVersionId, version, e.Dataset, e.SampleCount, e.Passed,
        System.Text.Json.JsonSerializer.Deserialize<EvaluationMetrics>(e.Metrics, JsonDefaults.Options)!,
        System.Text.Json.JsonSerializer.Deserialize<List<EvaluationCheck>>(e.Checks, JsonDefaults.Options)!, e.CreatedAt);

    private sealed record Limits(double MinAuc, double MaxFalseAlarmRate, int MaxP95Ms);
}

/// <summary>
/// Generated test data, the same for every run so versions can be compared. Normal samples follow the stored
/// histogram of each training input; abnormal ones push a third of the inputs 4 to 8 standard deviations away.
/// </summary>
public static class EvaluationData
{
    private const int Seed = 20_261_217;

    /// <summary>
    /// The order of the features in a model's input vector: the baseline's feature names sorted by ordinal comparison. The agent
    /// builds its input the same way, and the trainer writes the model in this order; the database (jsonb) does not keep key order.
    /// </summary>
    public static FeatureBaseline[] Ordered(IReadOnlyDictionary<string, FeatureBaseline> baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        return [.. baseline.OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Value)];
    }

    public static IReadOnlyList<float[]> Normal(IReadOnlyDictionary<string, FeatureBaseline> baseline, int count)
    {
        var features = Ordered(baseline);
        var random = new Random(Seed);
        return [.. Enumerable.Range(0, count).Select(_ => features.Select(b => Draw(b, random)).ToArray())];
    }

    public static IReadOnlyList<float[]> Anomalous(IReadOnlyDictionary<string, FeatureBaseline> baseline, int count)
    {
        var random = new Random(Seed + 1);
        var features = Ordered(baseline);
        var affected = Math.Max(1, features.Length / 3);
        return [.. Enumerable.Range(0, count).Select(_ =>
        {
            var sample = features.Select(b => Draw(b, random)).ToArray();
            foreach (var i in Enumerable.Range(0, features.Length).OrderBy(_ => random.Next()).Take(affected))
            {
                var shift = (4 + (4 * random.NextDouble())) * Math.Max(features[i].Std, 1e-6);
                sample[i] += (float)(random.Next(2) == 0 ? shift : -shift);
            }

            return sample;
        })];
    }

    /// <summary>At most <paramref name="count"/> of the readings, spread evenly over all of them (the order is kept).</summary>
    public static IReadOnlyList<float[]> Spread(IReadOnlyList<float[]> readings, int count)
    {
        ArgumentNullException.ThrowIfNull(readings);
        return readings.Count <= count ? readings : [.. Enumerable.Range(0, count).Select(i => readings[(int)((long)i * readings.Count / count)])];
    }

    /// <summary>
    /// Faults on real readings: a reading of the device with a third of its inputs pushed 4 to 8 standard deviations away. An input that
    /// barely moves counts as moving at least 1% of its level, as in the trainer: a fault is a change one would notice.
    /// </summary>
    public static IReadOnlyList<float[]> AnomalousFrom(IReadOnlyList<float[]> readings, IReadOnlyDictionary<string, FeatureBaseline> baseline, int count)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var random = new Random(Seed + 2);
        var features = Ordered(baseline);
        var affected = Math.Max(1, features.Length / 3);
        return [.. Enumerable.Range(0, count).Select(_ =>
        {
            var sample = (float[])readings[random.Next(readings.Count)].Clone();
            foreach (var i in Enumerable.Range(0, features.Length).OrderBy(_ => random.Next()).Take(affected))
            {
                var spread = Math.Max(features[i].Std, Math.Max(1e-3, 0.01 * Math.Max(1.0, Math.Abs(features[i].Mean))));
                var shift = (4 + (4 * random.NextDouble())) * spread;
                sample[i] += (float)(random.Next(2) == 0 ? shift : -shift);
            }

            return sample;
        })];
    }

    public static IReadOnlyList<float[]> Random(int width, int count)
    {
        var random = new Random(Seed);
        return [.. Enumerable.Range(0, count).Select(_ => Enumerable.Range(0, width).Select(_ => (float)((random.NextDouble() * 2) - 1)).ToArray())];
    }

    /// <summary>Probability that a random fault scores above a random normal sample; ties count half.</summary>
    public static double Auc(IReadOnlyList<float> normal, IReadOnlyList<float> anomalous)
    {
        ArgumentNullException.ThrowIfNull(normal);
        ArgumentNullException.ThrowIfNull(anomalous);
        if (normal.Count == 0 || anomalous.Count == 0)
        {
            return 0;
        }

        var sorted = normal.Order().ToArray();
        double wins = 0;
        foreach (var score in anomalous)
        {
            var below = LowerBound(sorted, score);
            var upTo = below;
            while (upTo < sorted.Length && sorted[upTo] == score)
            {
                upTo++;
            }

            wins += below + ((upTo - below) / 2d);
        }

        return wins / ((double)normal.Count * anomalous.Count);
    }

    private static int LowerBound(float[] sorted, float value)
    {
        var (low, high) = (0, sorted.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (sorted[middle] < value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static float Draw(FeatureBaseline b, Random random)
    {
        var total = b.HistogramCounts.Sum();
        if (total == 0 || b.HistogramEdges.Count != b.HistogramCounts.Count + 1)
        {
            return (float)b.Mean;
        }

        var target = random.NextInt64(total);
        var bin = 0;
        while (target >= b.HistogramCounts[bin])
        {
            target -= b.HistogramCounts[bin++];
        }

        return (float)(b.HistogramEdges[bin] + ((b.HistogramEdges[bin + 1] - b.HistogramEdges[bin]) * random.NextDouble()));
    }
}
