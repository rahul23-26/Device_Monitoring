using System.Globalization;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Models;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Rules;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using EdgeAI.Shared.Manifest;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Telemetry;

public sealed class MonitoringService(
    IEdgeAiDbContext db,
    INotificationPublisher notifications,
    ISystemConfigReader config,
    TimeProvider clock,
    ILogger<MonitoringService> logger) : IMonitoringService
{
    private static readonly TimeSpan HealthWindow = TimeSpan.FromMinutes(5);
    private const int CpuSamples = 3;

    public async Task<int> EvaluateDeviceHealthAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var since = now - HealthWindow;
        var seenSince = now.AddSeconds(-await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct));

        // Selected by arrival time, so a wrong device clock cannot hide a device from monitoring.
        var samples = (await db.DeviceTelemetry.AsNoTracking().Where(s => s.ReceivedAt >= since)
            .Select(s => new { s.DeviceId, s.CollectedAt, s.CpuPercent, s.MemoryUsedMb, s.MemoryTotalMb, s.DiskUsedMb, s.DiskTotalMb, s.TemperatureC }).ToListAsync(ct))
            .GroupBy(s => s.DeviceId).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.CollectedAt).Take(CpuSamples).ToList());
        var traffic = await db.InferenceTelemetry.AsNoTracking().Where(t => t.ReceivedAt >= since)
            .GroupBy(t => t.DeviceId)
            .Select(g => new { DeviceId = g.Key, Inferences = g.Sum(t => (long)t.InferenceCount), Failures = g.Sum(t => (long)t.FailureCount) })
            .ToDictionaryAsync(t => t.DeviceId, ct);
        var devices = await db.Devices.AsNoTracking().Select(d => new { d.Id, d.DeviceCode, d.Health, d.Status, Online = d.LastSeenAt > seenSince }).ToListAsync(ct);

        var changed = 0;
        foreach (var device in devices)
        {
            var recent = device.Online ? samples.GetValueOrDefault(device.Id) : null;
            var work = device.Online ? traffic.GetValueOrDefault(device.Id) : null;
            var latest = recent?[0];
            var verdict = DeviceHealthRule.Evaluate(new DeviceHealthInput(
                recent?.Average(s => s.CpuPercent),
                Percent(latest?.MemoryUsedMb, latest?.MemoryTotalMb),
                Percent(latest?.DiskUsedMb, latest?.DiskTotalMb),
                latest?.TemperatureC,
                work?.Inferences ?? 0,
                work?.Failures ?? 0));

            // Error means "online but unhealthy"; Offline, Maintenance and DeploymentInProgress belong to other owners.
            var unhealthy = verdict.Health == DeviceHealth.Unhealthy;
            if ((unhealthy && device.Status == DeviceStatus.Online) || (!unhealthy && device.Online && device.Status == DeviceStatus.Error))
            {
                var status = unhealthy ? DeviceStatus.Error : DeviceStatus.Online;
                await db.Devices.Where(d => d.Id == device.Id && d.Status == device.Status).ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, status), ct);
            }

            if (verdict.Health == device.Health)
            {
                continue;
            }

            changed++;
            await db.Devices.Where(d => d.Id == device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Health, verdict.Health).SetProperty(d => d.UpdatedAt, now), ct);
            logger.LogInformation("Device {Device} health {From} -> {To}: {Reasons}", device.DeviceCode, device.Health, verdict.Health, string.Join(", ", verdict.Reasons));
            if (verdict.Health is DeviceHealth.Degraded or DeviceHealth.Unhealthy && verdict.Health > device.Health)
            {
                await notifications.PublishAsync(new NotificationDraft("device.health", unhealthy ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                    $"Device {device.DeviceCode} is {verdict.Health}", string.Join(", ", verdict.Reasons), "Device", device.Id), ct);
            }
            else if (verdict.Health == DeviceHealth.Healthy && device.Health is DeviceHealth.Degraded or DeviceHealth.Unhealthy)
            {
                await notifications.PublishAsync(new NotificationDraft("device.health", NotificationSeverity.Info,
                    $"Device {device.DeviceCode} recovered", "All readings are back within limits.", "Device", device.Id), ct);
            }
        }

        var active = await db.DeploymentCampaigns.CountAsync(c => DeviceMapping.ActiveCampaignStatuses.Contains(c.Status), ct);
        var unhealthyCount = await db.Devices.CountAsync(d => d.Health == DeviceHealth.Unhealthy, ct);
        PlatformMetrics.SetFleet(new FleetGauges(devices.Count, devices.Count(d => d.Online), unhealthyCount, active));
        return changed;
    }

    public async Task<int> EvaluateDriftAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var window = Math.Max(1, await config.GetIntAsync(SystemConfigKeys.DriftWindowMinutes, 10, ct));
        var minSamples = Math.Max(1, await config.GetIntAsync(SystemConfigKeys.DriftMinSamples, 200, ct));
        var warning = (float)await config.GetDecimalAsync(SystemConfigKeys.DriftPsiWarning, (decimal)DriftRule.WarningPsi, ct);
        var critical = (float)await config.GetDecimalAsync(SystemConfigKeys.DriftPsiCritical, (decimal)DriftRule.CriticalPsi, ct);
        var from = now.AddMinutes(-window);
        var dayAgo = now.AddDays(-1);

        var versions = await db.ModelVersions.AsNoTracking()
            .Where(v => v.BaselineStats != null && db.InferenceTelemetry.Any(t => t.ModelVersionId == v.Id && t.WindowStart >= from))
            .Select(v => new { v.Id, v.Version, v.BaselineStats, ModelName = v.Model.Name }).ToListAsync(ct);

        var stored = 0;
        foreach (var version in versions)
        {
            var baseline = SpecParsing.ReadBaseline(version.BaselineStats)!;
            var totals = await AggregateAsync(version.Id, from, baseline, ct);
            var latest = await db.ModelDriftMetrics.AsNoTracking().Where(m => m.ModelVersionId == version.Id && m.ComputedAt >= dayAgo)
                .GroupBy(m => new { m.DeviceId, m.FeatureName }).Select(g => g.Max(m => m.Id)).ToListAsync(ct);
            var previous = await db.ModelDriftMetrics.AsNoTracking().Where(m => latest.Contains(m.Id))
                .ToDictionaryAsync(m => new Scope(m.DeviceId, m.FeatureName), m => m.DriftLevel, ct);

            var metrics = new List<ModelDriftMetric>();
            foreach (var (scope, acc) in totals.Where(t => t.Value.Count >= minSamples))
            {
                var b = baseline[scope.Feature];
                var psi = DriftRule.ComputePsi(b.HistogramCounts, acc.Bins);
                var level = DriftRule.Classify(psi, warning, critical);

                // Device rows are kept only while something is wrong (and once when it clears); the fleet row is kept every time.
                if (scope.DeviceId is not null && level == DriftLevel.None && previous.GetValueOrDefault(scope) == DriftLevel.None)
                {
                    continue;
                }

                metrics.Add(new ModelDriftMetric
                {
                    ModelVersionId = version.Id,
                    DeviceId = scope.DeviceId,
                    FeatureName = scope.Feature,
                    WindowStart = from,
                    WindowEnd = now,
                    Psi = psi,
                    MeanShiftZ = DriftRule.MeanShiftZ(b.Mean, b.Std, acc.Mean, acc.SampleCount),
                    BaselineMean = (float)b.Mean,
                    ObservedMean = (float)acc.Mean,
                    BaselineStd = (float)b.Std,
                    ObservedStd = (float)acc.Std,
                    SampleCount = acc.SampleCount,
                    DriftLevel = level,
                    ComputedAt = now,
                });
            }

            if (metrics.Count == 0)
            {
                continue;
            }

            db.ModelDriftMetrics.AddRange(metrics);
            await db.SaveChangesAsync(ct);
            db.ClearTracking();
            stored += metrics.Count;
            await AlertOnEscalationAsync(version.Id, $"{version.ModelName} {version.Version}", metrics, previous, ct);
        }

        return stored;
    }

    public async Task<int> ApplyRetentionAsync(CancellationToken ct)
    {
        var days = await config.GetIntAsync(SystemConfigKeys.TelemetryRetentionDays, 30, ct);
        if (days < 1)
        {
            return 0; // 0 disables deletion
        }

        var cutoff = clock.GetUtcNow().AddDays(-days);
        var removed = await db.InferenceTelemetry.Where(t => t.WindowStart < cutoff).ExecuteDeleteAsync(ct)
            + await db.DeviceTelemetry.Where(t => t.CollectedAt < cutoff).ExecuteDeleteAsync(ct)
            + await db.ModelDriftMetrics.Where(t => t.WindowStart < cutoff).ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            logger.LogInformation("Retention removed {Count} telemetry row(s) older than {Days} days", removed, days);
        }

        return removed;
    }

    /// <summary>One alert per scope when a level rises; staying at the same level is silent.</summary>
    private async Task AlertOnEscalationAsync(Guid versionId, string name, List<ModelDriftMetric> metrics, Dictionary<Scope, DriftLevel> previous, CancellationToken ct)
    {
        foreach (var group in metrics.GroupBy(m => m.DeviceId))
        {
            var escalated = group.Where(m => m.DriftLevel > previous.GetValueOrDefault(new Scope(m.DeviceId, m.FeatureName))).OrderByDescending(m => m.Psi).ToList();
            // A device drifting along with the fleet is already covered by the fleet alert.
            if (escalated.Count == 0 || (group.Key is not null && metrics.Any(m => m.DeviceId is null && m.DriftLevel >= escalated[0].DriftLevel)))
            {
                continue;
            }

            var where = group.Key is { } id ? "device " + await db.Devices.Where(d => d.Id == id).Select(d => d.DeviceCode).SingleAsync(ct) : "the fleet";
            var worst = escalated[0];
            await notifications.PublishAsync(new NotificationDraft(
                "model.drift",
                worst.DriftLevel == DriftLevel.Critical ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                $"{worst.DriftLevel} input drift: {name}",
                string.Create(CultureInfo.InvariantCulture, $"{escalated.Count} input(s) on {where} moved away from the training data, led by '{worst.FeatureName}' (PSI {worst.Psi:F2})."),
                "ModelVersion",
                versionId), ct);
        }
    }

    /// <summary>Sums the windows per device and for the fleet. Windows whose histogram does not match the baseline are skipped.</summary>
    private async Task<Dictionary<Scope, FeatureTotals>> AggregateAsync(Guid versionId, DateTimeOffset from, IReadOnlyDictionary<string, FeatureBaseline> baseline, CancellationToken ct)
    {
        var totals = new Dictionary<Scope, FeatureTotals>();
        var rows = db.InferenceTelemetry.AsNoTracking().Where(t => t.ModelVersionId == versionId && t.WindowStart >= from && t.InputStats != null)
            .Select(t => new { t.DeviceId, t.InputStats }).AsAsyncEnumerable();
        await foreach (var row in rows.WithCancellation(ct))
        {
            foreach (var (feature, stats) in JsonSerializer.Deserialize<Dictionary<string, FeatureStats>>(row.InputStats!, JsonDefaults.Options)!)
            {
                if (stats.Count <= 0 || !baseline.TryGetValue(feature, out var b) || stats.HistogramCounts?.Count != b.HistogramCounts.Count)
                {
                    continue;
                }

                foreach (var scope in new[] { new Scope(null, feature), new Scope(row.DeviceId, feature) })
                {
                    if (!totals.TryGetValue(scope, out var acc))
                    {
                        totals[scope] = acc = new FeatureTotals(b.HistogramCounts.Count);
                    }

                    acc.Add(stats);
                }
            }
        }

        return totals;
    }

    private static double? Percent(int? used, int? total) => used is { } u && total is > 0 ? 100d * u / total.Value : null;

    /// <summary>A feature on one device, or on the whole fleet when DeviceId is null.</summary>
    private readonly record struct Scope(Guid? DeviceId, string Feature);

    private sealed class FeatureTotals(int bins)
    {
        private double _sum;
        private double _sumOfSquares;

        public long Count { get; private set; }
        public long[] Bins { get; } = new long[bins];
        public int SampleCount => (int)Math.Min(int.MaxValue, Count);
        public double Mean => _sum / Count;
        public double Std => Count > 1 ? Math.Sqrt(Math.Max(0, (_sumOfSquares - (Count * Mean * Mean)) / (Count - 1))) : 0;

        public void Add(FeatureStats s)
        {
            Count += s.Count;
            _sum += s.Count * s.Mean;
            _sumOfSquares += ((s.Count - 1) * s.Std * s.Std) + (s.Count * s.Mean * s.Mean);
            for (var i = 0; i < Bins.Length; i++)
            {
                Bins[i] += s.HistogramCounts[i];
            }
        }
    }
}
