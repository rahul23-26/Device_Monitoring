using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Telemetry;

/// <summary>
/// Accepts device uploads. An id is acknowledged only once its row is committed, because the agent deletes
/// acknowledged items from its buffer. Items that can never be stored are returned as rejected, so one bad item
/// does not block the queue behind it.
/// </summary>
public sealed class TelemetryIngestService(
    IEdgeAiDbContext db,
    ITelemetryStore store,
    ICurrentActor actor,
    IPresenceService presence,
    ISystemConfigReader config,
    TimeProvider clock,
    ILogger<TelemetryIngestService> logger) : ITelemetryIngestService
{
    /// <summary>The agent uploads pages of 200; a lower configured limit would lock every agent out.</summary>
    private const int AgentPageSize = 200;
    private const int MaxFeatures = 256;
    private const int MaxSamplesPerWindow = 50;
    private const int MaxMessageLength = 500;
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    private Guid DeviceId => actor.DeviceId ?? throw new UnauthorizedException("A device certificate is required.");

    public async Task<TelemetryAck> IngestInferenceAsync(InferenceTelemetryBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var deviceId = DeviceId;
        await CheckSizeAsync(batch.Windows?.Count, "windows", ct);
        var windows = batch.Windows!;
        var now = clock.GetUtcNow();
        var versionIds = windows.Select(w => w.ModelVersionId).Distinct().ToList();
        var known = (await db.ModelVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id)).Select(v => v.Id).ToListAsync(ct)).ToHashSet();

        // In real operating mode generated data is refused for good: the agent drops it instead of sending it again.
        var simulationAllowed = await config.GetBoolAsync(SystemConfigKeys.SimulationAllowed, true, ct);
        var valid = windows.Where(w => known.Contains(w.ModelVersionId) && IsConsistent(w) && (simulationAllowed || DeviceMapping.ParseDataSource(w.DataSource) != DeviceDataSource.Simulated))
            .Select(w => Normalize(w, now)).ToList();
        var rejected = windows.Select(w => w.BatchId).Except(valid.Select(w => w.BatchId)).ToList();
        var stored = valid.Count == 0 ? 0 : await store.InsertWindowsAsync(deviceId, valid, now, ct);
        await presence.MarkSeenAsync(deviceId, new PresenceUpdate(true, null, null, actor.IpAddress), ct);

        // Re-sent windows were counted on their first arrival; counting them again would inflate the totals.
        if (stored == valid.Count)
        {
            foreach (var window in valid)
            {
                PlatformMetrics.Inferences.Add(window.SuccessCount, new KeyValuePair<string, object?>("result", "success"));
                PlatformMetrics.Inferences.Add(window.FailureCount, new KeyValuePair<string, object?>("result", "failure"));
                PlatformMetrics.WindowLatency.Record(window.LatencyAvgMs);
            }
        }

        return Acknowledge("inference", deviceId, valid.Select(w => w.BatchId).ToList(), stored, rejected);
    }

    public async Task<TelemetryAck> IngestDeviceAsync(DeviceTelemetryBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var deviceId = DeviceId;
        await CheckSizeAsync(batch.Samples?.Count, "samples", ct);
        var now = clock.GetUtcNow();
        var versionIds = batch.Samples!.Where(s => s.ModelVersionId is not null).Select(s => s.ModelVersionId!.Value).Distinct().ToList();
        var known = (await db.ModelVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id)).Select(v => v.Id).ToListAsync(ct)).ToHashSet();

        var valid = batch.Samples!.Where(IsConsistent).Select(s => s with
        {
            CollectedAt = Cap(s.CollectedAt, now),
            AgentVersion = Truncate(s.AgentVersion ?? string.Empty, 32),
            ModelVersionId = s.ModelVersionId is { } v && known.Contains(v) ? v : null,
        }).ToList();
        var rejected = batch.Samples!.Select(s => s.SampleId).Except(valid.Select(s => s.SampleId)).ToList();
        var stored = valid.Count == 0 ? 0 : await store.InsertSamplesAsync(deviceId, valid, now, ct);
        var latest = valid.MaxBy(s => s.CollectedAt);
        await presence.MarkSeenAsync(deviceId, new PresenceUpdate(true, latest?.AgentVersion, null, actor.IpAddress), ct);
        return Acknowledge("device", deviceId, valid.Select(s => s.SampleId).ToList(), stored, rejected);
    }

    private async Task CheckSizeAsync(int? count, string field, CancellationToken ct)
    {
        var max = Math.Max(AgentPageSize, await config.GetIntAsync(SystemConfigKeys.TelemetryMaxBatchSize, 500, ct));
        if (count is null or 0 || count > max)
        {
            throw new ValidationException([new ValidationFailure(field, $"Between 1 and {max} items are required.")]);
        }
    }

    private TelemetryAck Acknowledge(string kind, Guid deviceId, List<Guid> accepted, int stored, List<Guid> rejected)
    {
        var duplicates = accepted.Count - stored;
        Count("stored", stored);
        Count("duplicate", duplicates);
        Count("rejected", rejected.Count);
        if (rejected.Count > 0)
        {
            logger.LogWarning("Device {DeviceId} sent {Count} invalid {Kind} item(s); rejected permanently", deviceId, rejected.Count, kind);
        }

        return new TelemetryAck(accepted, stored, duplicates, rejected.Count == 0 ? null : rejected);

        void Count(string outcome, int value)
        {
            if (value > 0)
            {
                PlatformMetrics.Windows.Add(value, new KeyValuePair<string, object?>("kind", kind), new KeyValuePair<string, object?>("outcome", outcome));
            }
        }
    }

    private static bool IsConsistent(InferenceWindow w) =>
        w.BatchId != Guid.Empty && w.WindowEnd >= w.WindowStart
        && w.SuccessCount >= 0 && w.FailureCount >= 0 && w.AnomalyCount >= 0 && (long)w.SuccessCount + w.FailureCount == w.InferenceCount
        && w.LatencyAvgMs >= 0 && w.LatencyP50Ms >= 0 && w.LatencyP95Ms >= 0 && w.LatencyMaxMs >= 0
        && w.BytesRawInput >= 0 && w.BytesUploaded >= 0
        && (w.InputStats is null || w.InputStats.Count <= MaxFeatures);

    private static bool IsConsistent(DeviceSample s) =>
        s.SampleId != Guid.Empty && s.CpuPercent >= 0 && s.MemoryUsedMb >= 0 && s.MemoryTotalMb >= 0 && s.DiskUsedMb >= 0 && s.DiskTotalMb >= 0
        && s.UptimeSeconds >= 0 && s.NetworkRxBytes >= 0 && s.NetworkTxBytes >= 0 && s.BufferedItems >= 0;

    /// <summary>A device clock running ahead would put data in the future; such windows are moved to end at the server time.</summary>
    private static InferenceWindow Normalize(InferenceWindow w, DateTimeOffset now)
    {
        var end = Cap(w.WindowEnd, now);
        return w with
        {
            WindowStart = (end - (w.WindowEnd - w.WindowStart)).ToUniversalTime(),
            WindowEnd = end,
            ErrorSamples = w.ErrorSamples?.Take(MaxSamplesPerWindow).Select(e => e with { Code = Truncate(e.Code ?? "unknown", 64), Message = Truncate(e.Message ?? string.Empty, MaxMessageLength) }).ToList(),
            AnomalySamples = w.AnomalySamples?.Take(MaxSamplesPerWindow).ToList(),
            DataSource = DeviceMapping.ParseDataSource(w.DataSource).ToString(), // stored text of the enum
        };
    }

    private static DateTimeOffset Cap(DateTimeOffset value, DateTimeOffset now) => (value > now + ClockTolerance ? now : value).ToUniversalTime();

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
}
