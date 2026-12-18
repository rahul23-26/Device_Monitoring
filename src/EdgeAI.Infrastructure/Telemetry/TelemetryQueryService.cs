using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Application.Telemetry;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace EdgeAI.Infrastructure.Telemetry;

/// <summary>Aggregations behind the dashboard and telemetry screens. Uses PostgreSQL time bucketing, so it lives in Infrastructure.</summary>
public sealed class TelemetryQueryService(EdgeAiDbContext db, ISystemConfigReader config, TimeProvider clock) : ITelemetryQueryService
{
    private const int TopRows = 50;

    /// <summary>Latency means are weighted by successful requests; failed requests have no latency.</summary>
    private const string Aggregates = """
        sum(t.inference_count)::bigint AS inferences, sum(t.failure_count)::bigint AS failures, sum(t.anomaly_count)::bigint AS anomalies,
        coalesce(sum(t.latency_avg_ms::float8 * t.success_count) / nullif(sum(t.success_count), 0), 0)::float8 AS latency_avg,
        coalesce(sum(t.latency_p95_ms::float8 * t.success_count) / nullif(sum(t.success_count), 0), 0)::float8 AS latency_high,
        max(t.latency_max_ms)::float8 AS latency_max, sum(t.bytes_raw_input)::bigint AS raw_bytes, sum(t.bytes_uploaded)::bigint AS uploaded_bytes
        """;

    private const string Filter = """
        FROM inference_telemetry t
        WHERE t.window_start >= {0} AND t.window_start < {1} AND ({2} IS NULL OR t.model_version_id = ANY ({2})) AND ({3} IS NULL OR t.device_id = {3})
          AND ({4} IS NULL OR t.device_id IN (SELECT id FROM devices WHERE organisation_id = {4}))
          AND (NOT {5} OR t.data_source IN ('System', 'Mqtt'))
        """;

    public async Task<DashboardDto> DashboardAsync(TimeSpan range, bool realOnly, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (from, to, bucket) = new TelemetryRangeQuery { From = now - range, To = now }.Resolve(now);
        var offlineAfter = await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct);
        var seenSince = now.AddSeconds(-offlineAfter);

        var devices = realOnly ? db.Devices.Where(d => !d.TestFaults && (d.DataSource == DeviceDataSource.System || d.DataSource == DeviceDataSource.Mqtt)) : db.Devices;
        var total = await devices.CountAsync(ct);
        var online = await devices.CountAsync(d => d.LastSeenAt > seenSince, ct);
        var byHealth = await devices.GroupBy(d => d.Health).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var models = await db.Models.CountAsync(ct);
        var versions = await db.ModelVersions.CountAsync(v => v.Status == ModelVersionStatus.Released, ct);
        var campaigns = await db.DeploymentCampaigns.GroupBy(c => c.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var organisation = Organisation();
        var resources = await db.Database.SqlQuery<ResourceTotals>($"""
            SELECT coalesce(avg(s.cpu_percent), 0)::float8 AS cpu,
                   coalesce(avg(100.0 * s.memory_used_mb / nullif(s.memory_total_mb, 0)), 0)::float8 AS memory,
                   coalesce(avg(100.0 * s.disk_used_mb / nullif(s.disk_total_mb, 0)), 0)::float8 AS disk,
                   count(*)::int AS devices
            FROM devices d
            CROSS JOIN LATERAL (SELECT * FROM device_telemetry t WHERE t.device_id = d.id ORDER BY t.collected_at DESC LIMIT 1) s
            WHERE d.last_seen_at > {seenSince} AND ({organisation} IS NULL OR d.organisation_id = {organisation})
              AND (NOT {realOnly} OR (NOT d.test_faults AND d.data_source IN ('System', 'Mqtt')))
            """).ToListAsync(ct);
        var sources = (await db.Database.SqlQuery<SourceRow>($"""
            SELECT coalesce(sum(t.inference_count) FILTER (WHERE t.data_source IN ('System', 'Mqtt')), 0)::bigint AS real,
                   coalesce(sum(t.inference_count) FILTER (WHERE t.data_source = 'Simulated'), 0)::bigint AS simulated,
                   coalesce(sum(t.inference_count) FILTER (WHERE t.data_source = 'Unknown'), 0)::bigint AS unlabelled
            FROM inference_telemetry t
            WHERE t.window_start >= {from} AND t.window_start < {to} AND ({organisation} IS NULL OR t.device_id IN (SELECT id FROM devices WHERE organisation_id = {organisation}))
            """).ToListAsync(ct)).Single();
        var drift = await VisibleDrift(db).CountAsync(m => m.DriftLevel != DriftLevel.None, ct);
        var summary = (await TotalsAsync(from, to, null, null, ct, realOnly)).ToSummary();
        var trend = await SeriesAsync(from, to, bucket, null, null, ct, realOnly);

        var r = resources[0];
        var kpis = new DashboardKpisDto(
            total, online, total - online, models, versions,
            DeviceMapping.ActiveCampaignStatuses.Sum(s => campaigns.GetValueOrDefault(s)),
            campaigns.GetValueOrDefault(CampaignStatus.Successful),
            campaigns.GetValueOrDefault(CampaignStatus.Failed) + campaigns.GetValueOrDefault(CampaignStatus.RolledBack),
            summary.LatencyAvgMs, summary.Inferences, summary.ErrorRate,
            new ResourceUtilizationDto(Math.Round(r.Cpu, 1), Math.Round(r.Memory, 1), Math.Round(r.Disk, 1), r.Devices));
        return new DashboardDto(from, to, now, kpis, summary.TransferSavings,
            Enum.GetValues<DeviceHealth>().ToDictionary(h => h, h => byHealth.GetValueOrDefault(h)), drift, trend,
            realOnly, new InferenceSourcesDto(sources.Real, sources.Simulated, sources.Unlabelled));
    }

    public async Task<DeviceTelemetryDto> DeviceAsync(Guid deviceId, TelemetryRangeQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var code = await db.Devices.Where(d => d.Id == deviceId).Select(d => d.DeviceCode).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Device", deviceId);
        var (from, to, bucket) = query.Resolve(clock.GetUtcNow());
        var totals = await TotalsAsync(from, to, null, deviceId, ct);
        var series = await SeriesAsync(from, to, bucket, null, deviceId, ct);
        var resources = await db.Database.SqlQuery<ResourceRow>($"""
            SELECT date_bin(make_interval(secs => {bucket}), t.collected_at, {from}) AS bucket_start,
                   avg(t.cpu_percent)::float8 AS cpu,
                   coalesce(avg(100.0 * t.memory_used_mb / nullif(t.memory_total_mb, 0)), 0)::float8 AS memory,
                   coalesce(avg(100.0 * t.disk_used_mb / nullif(t.disk_total_mb, 0)), 0)::float8 AS disk,
                   avg(t.temperature_c)::float8 AS temperature,
                   max(t.buffered_items) AS buffered,
                   count(*)::int AS samples,
                   greatest(0, max(extract(epoch FROM t.received_at - t.collected_at)))::float8 AS delay
            FROM device_telemetry t
            WHERE t.device_id = {deviceId} AND t.collected_at >= {from} AND t.collected_at < {to}
            GROUP BY 1 ORDER BY 1
            """).ToListAsync(ct);
        return new DeviceTelemetryDto(deviceId, code, from, to, bucket, totals.ToSummary(), series,
            resources.Select(r => new ResourcePointDto(r.BucketStart, Math.Round(r.Cpu, 1), Math.Round(r.Memory, 1), Math.Round(r.Disk, 1),
                r.Temperature is { } t ? Math.Round(t, 1) : null, r.Buffered, r.Samples, Math.Round(r.Delay, 1))).ToList());
    }

    public async Task<ModelTelemetryDto> ModelAsync(Guid modelId, TelemetryRangeQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var name = await db.Models.Where(m => m.Id == modelId).Select(m => m.Name).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Model", modelId);
        var versions = await db.ModelVersions.Where(v => v.ModelId == modelId).OrderByDescending(v => v.CreatedAt).Select(v => new { v.Id, v.Version, v.Status }).ToListAsync(ct);
        var (from, to, bucket) = query.Resolve(clock.GetUtcNow());
        var ids = versions.Select(v => v.Id).ToArray();
        var rows = (await GroupedAsync(GroupBy.Version, from, to, ids, null, ct)).ToDictionary(g => g.Id);
        var totals = await TotalsAsync(from, to, ids, null, ct);
        return new ModelTelemetryDto(modelId, name, from, to, bucket, totals.ToSummary(),
            versions.Select(v =>
            {
                var row = rows.GetValueOrDefault(v.Id) ?? new GroupRow();
                return new VersionMetricsDto(v.Id, v.Version, v.Status, row.Members, row.ToSummary());
            }).ToList(),
            await SeriesAsync(from, to, bucket, ids, null, ct));
    }

    public async Task<VersionTelemetryDto> VersionAsync(Guid modelId, Guid versionId, TelemetryRangeQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var version = await db.ModelVersions.Where(v => v.Id == versionId && v.ModelId == modelId).Select(v => v.Version).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("ModelVersion", versionId);
        var (from, to, bucket) = query.Resolve(clock.GetUtcNow());
        Guid[] ids = [versionId];
        var totals = await TotalsAsync(from, to, ids, null, ct);
        var groups = await GroupedAsync(GroupBy.Device, from, to, ids, null, ct);
        var names = await DeviceNamesAsync(groups, ct);
        return new VersionTelemetryDto(modelId, versionId, version, from, to, bucket, totals.ToSummary(),
            groups.OrderByDescending(g => g.Inferences).Select(g => new DeviceMetricsDto(g.Id, names[g.Id].Code, names[g.Id].Name, g.ToSummary())).ToList(),
            await SeriesAsync(from, to, bucket, ids, null, ct));
    }

    public async Task<ErrorAnalysisDto> ErrorsAsync(TelemetryRangeQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (from, to, _) = query.Resolve(clock.GetUtcNow());
        var totals = await TotalsAsync(from, to, null, null, ct);
        var organisation = Organisation();
        var codes = await db.Database.SqlQuery<ErrorRow>($"""
            SELECT e ->> 'code' AS code, sum((e ->> 'count')::bigint)::bigint AS occurrences, max(e ->> 'message') AS sample,
                   count(DISTINCT t.device_id)::int AS devices, max(t.window_end) AS last_seen
            FROM inference_telemetry t CROSS JOIN LATERAL jsonb_array_elements(t.error_samples) e
            WHERE t.window_start >= {from} AND t.window_start < {to} AND ({organisation} IS NULL OR t.device_id IN (SELECT id FROM devices WHERE organisation_id = {organisation}))
            GROUP BY 1 ORDER BY 2 DESC LIMIT {TopRows}
            """).ToListAsync(ct);
        var devices = (await GroupedAsync(GroupBy.Device, from, to, null, null, ct)).Where(g => g.Failures > 0).OrderByDescending(g => g.Failures).Take(TopRows).ToList();
        var versions = (await GroupedAsync(GroupBy.Version, from, to, null, null, ct)).Where(g => g.Failures > 0).OrderByDescending(g => g.Failures).Take(TopRows).ToList();
        var deviceNames = await DeviceNamesAsync(devices, ct);
        var versionIds = versions.Select(v => v.Id).ToList();
        var versionNames = await db.ModelVersions.Where(v => versionIds.Contains(v.Id)).Select(v => new { v.Id, Name = v.Model.Name + " " + v.Version }).ToDictionaryAsync(v => v.Id, v => v.Name, ct);
        return new ErrorAnalysisDto(from, to, totals.Failures, totals.ToSummary().ErrorRate,
            codes.Select(c => new ErrorGroupDto(c.Code ?? "unknown", c.Occurrences, c.Sample, c.Devices, c.LastSeen)).ToList(),
            devices.Select(d => new ErrorSourceDto(d.Id, deviceNames[d.Id].Code, d.Failures, d.Inferences, d.ToSummary().ErrorRate)).ToList(),
            versions.Select(v => new ErrorSourceDto(v.Id, versionNames[v.Id], v.Failures, v.Inferences, v.ToSummary().ErrorRate)).ToList());
    }

    public async Task<TransferSavingsReportDto> TransferSavingsAsync(TelemetryRangeQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (from, to, _) = query.Resolve(clock.GetUtcNow());
        var totals = await TotalsAsync(from, to, null, null, ct);
        var groups = (await GroupedAsync(GroupBy.Device, from, to, null, null, ct)).OrderByDescending(g => g.RawBytes).Take(TopRows).ToList();
        var names = await DeviceNamesAsync(groups, ct);
        return new TransferSavingsReportDto(from, to, totals.ToSummary().TransferSavings,
            groups.Select(g => new DeviceTransferDto(g.Id, names[g.Id].Code, names[g.Id].Name, g.ToSummary().TransferSavings)).ToList());
    }

    /// <summary>The newest result per version, device (or fleet) and feature within the last day.</summary>
    internal static IQueryable<Domain.Entities.ModelDriftMetric> LatestDrift(EdgeAiDbContext db) =>
        db.ModelDriftMetrics.FromSqlRaw("""
            SELECT DISTINCT ON (model_version_id, device_id, feature_name) *
            FROM model_drift_metrics WHERE window_start >= now() - interval '1 day'
            ORDER BY model_version_id, device_id, feature_name, id DESC
            """).AsNoTracking();

    /// <summary>Fleet rows for everyone; device rows only for devices the user may see.</summary>
    internal static IQueryable<Domain.Entities.ModelDriftMetric> VisibleDrift(EdgeAiDbContext db) => LatestDrift(db).Where(m => m.DeviceId == null || db.Devices.Any(d => d.Id == m.DeviceId));

    private async Task<Dictionary<Guid, (string Code, string Name)>> DeviceNamesAsync(IReadOnlyList<GroupRow> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        return (await db.Devices.Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.DeviceCode, d.Name }).ToListAsync(ct)).ToDictionary(d => d.Id, d => (d.DeviceCode, d.Name));
    }

    private async Task<GroupRow> TotalsAsync(DateTimeOffset from, DateTimeOffset to, Guid[]? versionIds, Guid? deviceId, CancellationToken ct, bool realOnly = false) =>
        (await GroupedAsync(GroupBy.None, from, to, versionIds, deviceId, ct, realOnly)).SingleOrDefault() ?? new GroupRow();

    private Task<List<GroupRow>> GroupedAsync(GroupBy groupBy, DateTimeOffset from, DateTimeOffset to, Guid[]? versionIds, Guid? deviceId, CancellationToken ct, bool realOnly = false)
    {
        var (key, member) = groupBy switch
        {
            GroupBy.Device => ("t.device_id", "t.model_version_id"),
            GroupBy.Version => ("t.model_version_id", "t.device_id"),
            _ => ("'00000000-0000-0000-0000-000000000000'::uuid", "t.device_id"),
        };
        var sql = $"SELECT {key} AS id, count(DISTINCT {member})::int AS members, {Aggregates} {Filter} GROUP BY 1";
        return db.Database.SqlQueryRaw<GroupRow>(sql, Parameters(from, to, versionIds, deviceId, realOnly)).ToListAsync(ct);
    }

    private async Task<IReadOnlyList<InferencePointDto>> SeriesAsync(DateTimeOffset from, DateTimeOffset to, int bucketSeconds, Guid[]? versionIds, Guid? deviceId, CancellationToken ct, bool realOnly = false)
    {
        const string bucket = "date_bin(make_interval(secs => {6}), t.window_start, {0})";
        var sql = $"SELECT {bucket} AS bucket_start, {Aggregates} {Filter} GROUP BY 1 ORDER BY 1";
        var rows = await db.Database.SqlQueryRaw<SeriesRow>(sql, [.. Parameters(from, to, versionIds, deviceId, realOnly), bucketSeconds]).ToListAsync(ct);
        return rows.Select(r =>
        {
            var s = r.ToSummary();
            return new InferencePointDto(r.BucketStart, s.Inferences, s.Failures, s.Anomalies, s.ErrorRate, s.LatencyAvgMs, s.LatencyP95Ms, s.LatencyMaxMs, r.RawBytes, r.UploadedBytes);
        }).ToList();
    }

    private object[] Parameters(DateTimeOffset from, DateTimeOffset to, Guid[]? versionIds, Guid? deviceId, bool realOnly) =>
    [
        new NpgsqlParameter("from", NpgsqlDbType.TimestampTz) { Value = from },
        new NpgsqlParameter("to", NpgsqlDbType.TimestampTz) { Value = to },
        new NpgsqlParameter("versions", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = versionIds ?? (object)DBNull.Value },
        new NpgsqlParameter("device", NpgsqlDbType.Uuid) { Value = deviceId ?? (object)DBNull.Value },
        Organisation(),
        new NpgsqlParameter("real_only", NpgsqlDbType.Boolean) { Value = realOnly },
    ];

    private NpgsqlParameter Organisation() => new("organisation", NpgsqlDbType.Uuid) { Value = db.OrganisationId ?? (object)DBNull.Value };

    private enum GroupBy
    {
        None,
        Device,
        Version,
    }

    internal class AggregateRow
    {
        public long Inferences { get; set; }
        public long Failures { get; set; }
        public long Anomalies { get; set; }
        public double LatencyAvg { get; set; }
        public double LatencyHigh { get; set; }
        public double LatencyMax { get; set; }
        public long RawBytes { get; set; }
        public long UploadedBytes { get; set; }

        public InferenceSummaryDto ToSummary() => new(Inferences, Failures, Anomalies, Inferences == 0 ? 0 : Math.Round((double)Failures / Inferences, 4),
            Math.Round(LatencyAvg, 2), Math.Round(LatencyHigh, 2), Math.Round(LatencyMax, 2), TransferSavingsDto.Create(RawBytes, UploadedBytes));
    }

    internal sealed class GroupRow : AggregateRow
    {
        public Guid Id { get; set; }
        public int Members { get; set; }
    }

    internal sealed class SeriesRow : AggregateRow
    {
        public DateTimeOffset BucketStart { get; set; }
    }

    internal sealed record SourceRow(long Real, long Simulated, long Unlabelled);

    internal sealed record ResourceTotals(double Cpu, double Memory, double Disk, int Devices);

    internal sealed record ResourceRow(DateTimeOffset BucketStart, double Cpu, double Memory, double Disk, double? Temperature, int Buffered, int Samples, double Delay);

    internal sealed record ErrorRow(string? Code, long Occurrences, string? Sample, int Devices, DateTimeOffset LastSeen);
}

public sealed class DriftQueryService(EdgeAiDbContext db, TimeProvider clock) : IDriftQueryService
{
    private const int MaxRows = 5000;

    public async Task<IReadOnlyList<DriftMetricDto>> OverviewAsync(CancellationToken ct) =>
        await Project(TelemetryQueryService.LatestDrift(db).Where(m => m.DeviceId == null).OrderByDescending(m => m.Psi)).ToListAsync(ct);

    public async Task<IReadOnlyList<DriftMetricDto>> AlertsAsync(CancellationToken ct) =>
        await Project(TelemetryQueryService.VisibleDrift(db).Where(m => m.DriftLevel != DriftLevel.None).OrderByDescending(m => m.Psi)).ToListAsync(ct);

    public async Task<IReadOnlyList<DriftMetricDto>> ModelAsync(Guid modelId, DriftQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!await db.Models.AnyAsync(m => m.Id == modelId, ct))
        {
            throw new NotFoundException("Model", modelId);
        }

        if (query.DeviceId is { } deviceId && !await db.Devices.AnyAsync(d => d.Id == deviceId, ct))
        {
            throw new NotFoundException("Device", deviceId);
        }

        var now = clock.GetUtcNow();
        var (from, to, _) = new TelemetryRangeQuery { From = query.From ?? (query.To ?? now).AddDays(-1), To = query.To }.Resolve(now);
        // Without a device filter the series is the fleet level, so device rows never mix into it.
        var q = db.ModelDriftMetrics.AsNoTracking().Where(m => m.ModelVersion.ModelId == modelId && m.DeviceId == query.DeviceId && m.ComputedAt >= from && m.ComputedAt <= to);
        if (query.VersionId is { } versionId) q = q.Where(m => m.ModelVersionId == versionId);
        var latest = await Project(q.OrderByDescending(m => m.Id).Take(MaxRows)).ToListAsync(ct);
        latest.Reverse();
        return latest;
    }

    private static IQueryable<DriftMetricDto> Project(IQueryable<Domain.Entities.ModelDriftMetric> q) =>
        q.Select(m => new DriftMetricDto(m.ModelVersion.ModelId, m.ModelVersion.Model.Name, m.ModelVersionId, m.ModelVersion.Version, m.DeviceId, m.Device == null ? null : m.Device.DeviceCode,
            m.FeatureName, m.Psi, m.MeanShiftZ, m.BaselineMean, m.ObservedMean, m.BaselineStd, m.ObservedStd, m.SampleCount, m.DriftLevel, m.WindowStart, m.WindowEnd, m.ComputedAt));
}
