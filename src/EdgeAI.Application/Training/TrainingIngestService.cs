using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Training;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Training;

/// <summary>What devices send for automatic training: their readings, and what their own trainings found.</summary>
public interface ITrainingIngestService
{
    /// <summary>Stores a batch of the calling device's readings; returns how many were new (a re-sent batch adds nothing).</summary>
    Task<int> AddReadingsAsync(AgentReadingBatch batch, CancellationToken ct);

    /// <summary>Records a training the calling device ran; a model that passed its test waits for the platform to register it.</summary>
    Task<TrainingRunStatus> ReportRunAsync(AgentTrainingRun run, CancellationToken ct);
}

public sealed partial class TrainingIngestService(IEdgeAiDbContext db, IObjectStorage storage, ICurrentActor actor, TimeProvider clock) : ITrainingIngestService
{
    public const int MaxReadingsPerBatch = 1000;
    public const int MaxFeatures = 64;
    public const int MaxModelBytes = 5 * 1024 * 1024;
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan MaxAhead = TimeSpan.FromMinutes(5);

    public async Task<int> AddReadingsAsync(AgentReadingBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var deviceId = actor.DeviceId ?? throw new UnauthorizedException("Only a device can send its readings.");
        var features = CheckFeatures(batch.Features);
        if (batch.Readings is null || batch.Readings.Count > MaxReadingsPerBatch)
        {
            throw new BusinessRuleException("too_many_readings", $"At most {MaxReadingsPerBatch} readings per batch.");
        }

        var now = clock.GetUtcNow();
        // Readings the platform cannot use are skipped, not refused: the agent must not resend them forever.
        // Times to whole microseconds, as the database keeps them: a reading sent again must match the stored one exactly.
        var readings = batch.Readings
            .Where(r => r.Values is not null && r.Values.Count == features.Count && r.Values.All(double.IsFinite) && r.Ts <= now + MaxAhead && r.Ts >= now - MaxAge)
            .Select(r => r with { Ts = new DateTimeOffset(r.Ts.UtcTicks - (r.Ts.UtcTicks % 10), TimeSpan.Zero) })
            .GroupBy(r => r.Ts).Select(g => g.First())
            .ToList();

        var dataset = await FindOrCreateDatasetAsync(deviceId, features, now, ct);
        dataset.DeviceSampleCount = Math.Max(0, batch.DeviceSampleCount);
        dataset.UpdatedAt = now;
        var added = 0;
        if (readings.Count > 0)
        {
            var from = readings.Min(r => r.Ts);
            var to = readings.Max(r => r.Ts);
            var known = (await db.TrainingReadings.Where(r => r.DatasetId == dataset.Id && r.Ts >= from && r.Ts <= to).Select(r => r.Ts).ToListAsync(ct)).ToHashSet();
            foreach (var reading in readings.Where(r => !known.Contains(r.Ts)))
            {
                db.TrainingReadings.Add(new TrainingReading { Dataset = dataset, Ts = reading.Ts, Values = [.. reading.Values] });
                added++;
                dataset.FirstReadingAt = dataset.FirstReadingAt is { } first && first <= reading.Ts ? first : reading.Ts;
                dataset.LastReadingAt = dataset.LastReadingAt is { } last && last >= reading.Ts ? last : reading.Ts;
            }

            dataset.SampleCount += added;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    public async Task<TrainingRunStatus> ReportRunAsync(AgentTrainingRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var deviceId = actor.DeviceId ?? throw new UnauthorizedException("Only a device can report its training.");
        var existing = await db.TrainingRuns.Where(r => r.DeviceId == deviceId && r.AgentRunId == run.RunId).Select(r => (TrainingRunStatus?)r.Status).FirstOrDefaultAsync(ct);
        if (existing is { } status)
        {
            return status;
        }

        var features = CheckFeatures(run.Features);
        var device = await db.Devices.Where(d => d.Id == deviceId)
            .Select(d => new { d.Id, d.DeviceCode, d.DeviceClassId, CategoryId = d.DeviceTypeId == null ? (Guid?)null : db.DeviceTypes.Where(t => t.Id == d.DeviceTypeId).Select(t => (Guid?)t.CategoryId).FirstOrDefault() })
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Device", deviceId);
        var now = clock.GetUtcNow();
        var outcome = run.Outcome?.Trim().ToLowerInvariant();
        var entity = new TrainingRun
        {
            Scope = TrainingScope.Device,
            TrainedOn = TrainingLocation.Device,
            DeviceId = device.Id,
            DeviceClassId = device.DeviceClassId,
            DeviceCategoryId = device.CategoryId,
            DeviceCodes = [device.DeviceCode],
            SchemaKey = ModelTraining.SchemaKey(features),
            Features = [.. features],
            Samples = Math.Max(0, run.Samples),
            TrainingSamples = Math.Max(0, run.TrainingSamples),
            HoldoutSamples = Math.Max(0, run.HoldoutSamples),
            Components = run.Components,
            ExplainedVariance = Finite(run.ExplainedVariance),
            Threshold = Finite(run.Threshold),
            FalseAlarmRate = Finite(run.FalseAlarmRate),
            CurrentFalseAlarmRate = Finite(run.CurrentFalseAlarmRate),
            CurrentModelVersion = Clean(run.CurrentModelVersion, 64),
            Status = outcome switch
            {
                AgentTrainingOutcomes.Candidate => TrainingRunStatus.Received,
                AgentTrainingOutcomes.Kept => TrainingRunStatus.Kept,
                AgentTrainingOutcomes.Rejected => TrainingRunStatus.Rejected,
                _ => TrainingRunStatus.Failed,
            },
            Reason = Clean(run.Reason, 1024) ?? "no reason given",
            AgentRunId = run.RunId,
            StartedAt = Past(run.StartedAt, now),
            FinishedAt = Past(run.FinishedAt, now),
            CreatedAt = now,
            UpdatedAt = now,
        };

        if (entity.Status == TrainingRunStatus.Received)
        {
            var model = Decode(run.ModelBase64);
            if (entity.Threshold is not > 0)
            {
                throw new BusinessRuleException("threshold_missing", "A model sent for deployment needs the threshold it was tested with.");
            }

            entity.ModelObjectKey = $"training/{device.Id:N}/{entity.Id:N}.onnx";
            using var stream = new MemoryStream(model, writable: false);
            await storage.PutAsync(entity.ModelObjectKey, stream, "application/octet-stream", ct);
            entity.BaselineStats = run.Baseline is { Count: > 0 } baseline && baseline.Keys.All(features.Contains)
                ? JsonSerializer.Serialize(baseline, JsonDefaults.Options)
                : null;
        }

        db.TrainingRuns.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity.Status;
    }

    private async Task<TrainingDataset> FindOrCreateDatasetAsync(Guid deviceId, IReadOnlyList<string> features, DateTimeOffset now, CancellationToken ct)
    {
        var key = ModelTraining.SchemaKey(features);
        var dataset = await db.TrainingDatasets.SingleOrDefaultAsync(d => d.DeviceId == deviceId && d.SchemaKey == key, ct);
        if (dataset is not null)
        {
            return dataset;
        }

        dataset = new TrainingDataset { DeviceId = deviceId, SchemaKey = key, Features = [.. features], CreatedAt = now, UpdatedAt = now };
        db.TrainingDatasets.Add(dataset);
        return dataset;
    }

    /// <summary>Feature names in ordinal order, unique, of reasonable length and characters: they become model inputs and column names.</summary>
    internal static List<string> CheckFeatures(IReadOnlyList<string>? features)
    {
        if (features is null || features.Count < 2 || features.Count > MaxFeatures)
        {
            throw new BusinessRuleException("features_invalid", $"Between 2 and {MaxFeatures} features are needed.");
        }

        var list = features.ToList();
        if (list.Any(f => f is null || !FeatureName().IsMatch(f)))
        {
            throw new BusinessRuleException("features_invalid", "Feature names are 1 to 64 letters, digits, '.', '_', ':' or '-'.");
        }

        if (!list.SequenceEqual(list.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            throw new BusinessRuleException("features_invalid", "Feature names must be unique and in ordinal order.");
        }

        return list;
    }

    private static byte[] Decode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || base64.Length > MaxModelBytes * 4 / 3 + 4)
        {
            throw new BusinessRuleException("model_missing", $"A model sent for deployment must be attached (ONNX, at most {MaxModelBytes / 1024 / 1024} MB).");
        }

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new BusinessRuleException("model_invalid", "The attached model is not valid base64.");
        }
    }

    private static double? Finite(double? value) => value is { } v && double.IsFinite(v) ? v : null;

    private static DateTimeOffset Past(DateTimeOffset value, DateTimeOffset now) => value > now || value == default ? now : value;

    internal static string? Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(text.Length, max));
        foreach (var c in text.Trim())
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
            if (builder.Length >= max)
            {
                break;
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")]
    private static partial Regex FeatureName();
}
