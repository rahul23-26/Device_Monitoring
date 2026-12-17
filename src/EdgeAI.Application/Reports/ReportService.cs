using System.Globalization;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Approvals;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Reports;

public sealed record ReportRangeQuery
{
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
}

public sealed record ReportInfoDto(string Name, string Title, string Description);

/// <summary>Use of one model version and what it costs, next to the same work done in a cloud service. Prices come from the settings.</summary>
public sealed record AiUsageRowDto(
    Guid ModelId, string ModelName, Guid ModelVersionId, string Version, int Devices, long Inferences, long Failures, long Anomalies, double LatencyAvgMs,
    long RawBytes, long UploadedBytes, decimal EdgeTransferCost, decimal CloudCost);

public sealed record AiUsageDto(
    DateTimeOffset From, DateTimeOffset To, string Currency, decimal CloudPer1000Inferences, decimal TransferPerGb, decimal EdgeDevicePerMonth,
    long Inferences, int Devices, decimal EdgeCost, decimal CloudCost, decimal Saved, IReadOnlyList<AiUsageRowDto> Models,
    AssistantSpendDto Assistant);

/// <summary>What the AI assistant (language model) cost in the period, in USD as billed by the provider.</summary>
public sealed record AssistantSpendDto(int Requests, long InputTokens, long OutputTokens, decimal CostUsd);

public interface IReportService
{
    IReadOnlyList<ReportInfoDto> Available();
    Task<AiUsageDto> AiUsageAsync(ReportRangeQuery query, CancellationToken ct);
    /// <summary>The report as CSV rows; the first row holds the column names.</summary>
    Task<IReadOnlyList<string?[]>> BuildAsync(string name, ReportRangeQuery query, CancellationToken ct);
}

public sealed class ReportService(IEdgeAiDbContext db, ISystemConfigReader config, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IReportService
{
    private const int MaxRows = 50_000;
    private const double GigaByte = 1_000_000_000;

    private static readonly Dictionary<string, (string Permission, string Title, string Description)> Reports = new(StringComparer.Ordinal)
    {
        ["devices"] = (PermissionCodes.DevicesRead, "Device inventory", "Every gateway with class, groups, state and installed model."),
        ["deployments"] = (PermissionCodes.DeploymentsRead, "Rollouts", "Rollouts created in the period with result and duration."),
        ["rollbacks"] = (PermissionCodes.DeploymentsRead, "Rollbacks", "Rollbacks in the period with cause and duration against the 120 s target."),
        ["approvals"] = (PermissionCodes.DeploymentsRead, "Approvals", "Who asked, who decided, when and why."),
        ["ai-usage"] = (PermissionCodes.TelemetryRead, "AI use and cost", "Inferences, errors, data volume and cost per model version."),
        ["reviews"] = (PermissionCodes.TelemetryRead, "Judged anomalies", "Anomalies with the verdict of a person; usable as labelled data."),
        ["audit"] = (PermissionCodes.AuditRead, "Audit trail", "Every recorded action in the period."),
    };

    public IReadOnlyList<ReportInfoDto> Available() => [.. Reports.Where(r => actor.HasPermission(r.Value.Permission)).Select(r => new ReportInfoDto(r.Key, r.Value.Title, r.Value.Description))];

    public async Task<AiUsageDto> AiUsageAsync(ReportRangeQuery query, CancellationToken ct)
    {
        var (from, to) = Resolve(query);
        var perThousand = await config.GetDecimalAsync(SystemConfigKeys.CostCloudPer1000Inferences, 0.80m, ct);
        var perGb = await config.GetDecimalAsync(SystemConfigKeys.CostTransferPerGb, 8m, ct);
        var perDevice = await config.GetDecimalAsync(SystemConfigKeys.CostEdgeDevicePerMonth, 0m, ct);
        var windows = db.InferenceTelemetry.AsNoTracking().Where(t => t.WindowStart >= from && t.WindowStart < to && db.Devices.Any(d => d.Id == t.DeviceId));
        var rows = await windows.GroupBy(t => new { t.ModelVersionId, t.ModelVersion.Version, t.ModelVersion.ModelId, t.ModelVersion.Model.Name })
            .Select(g => new
            {
                g.Key, Devices = g.Select(t => t.DeviceId).Distinct().Count(),
                Inferences = g.Sum(t => (long)t.InferenceCount), Successes = g.Sum(t => (long)t.SuccessCount), Failures = g.Sum(t => (long)t.FailureCount), Anomalies = g.Sum(t => (long)t.AnomalyCount),
                Latency = g.Sum(t => (double)t.LatencyAvgMs * t.SuccessCount), Raw = g.Sum(t => t.BytesRawInput), Uploaded = g.Sum(t => t.BytesUploaded),
            }).ToListAsync(ct);
        var devices = await windows.Select(t => t.DeviceId).Distinct().CountAsync(ct);
        // In the cloud every raw reading would have to be sent first.
        var models = rows.OrderByDescending(r => r.Inferences).Select(r => new AiUsageRowDto(r.Key.ModelId, r.Key.Name, r.Key.ModelVersionId, r.Key.Version, r.Devices, r.Inferences, r.Failures, r.Anomalies,
            r.Successes == 0 ? 0 : Math.Round(r.Latency / r.Successes, 2), r.Raw, r.Uploaded, Cost(r.Uploaded, perGb), Cost(r.Raw, perGb) + (r.Inferences / 1000m * perThousand))).ToList();
        var assistant = await db.AssistantRequests.AsNoTracking().Where(r => r.CreatedAt >= from && r.CreatedAt < to).GroupBy(_ => 1)
            .Select(g => new AssistantSpendDto(g.Count(), g.Sum(r => r.InputTokens), g.Sum(r => r.OutputTokens), g.Sum(r => r.CostUsd))).SingleOrDefaultAsync(ct) ?? new AssistantSpendDto(0, 0, 0, 0);
        var edge = models.Sum(m => m.EdgeTransferCost) + (perDevice * devices * (decimal)((to - from).TotalDays / 30.44));
        var cloud = models.Sum(m => m.CloudCost);
        return new AiUsageDto(from, to, await config.GetStringAsync(SystemConfigKeys.CostCurrency, "INR", ct), perThousand, perGb, perDevice,
            models.Sum(m => m.Inferences), devices, Math.Round(edge, 4), Math.Round(cloud, 4), Math.Round(cloud - edge, 4),
            [.. models.Select(m => m with { EdgeTransferCost = Math.Round(m.EdgeTransferCost, 4), CloudCost = Math.Round(m.CloudCost, 4) })],
            assistant with { CostUsd = Math.Round(assistant.CostUsd, 4) });
    }

    public async Task<IReadOnlyList<string?[]>> BuildAsync(string name, ReportRangeQuery query, CancellationToken ct)
    {
        if (!Reports.TryGetValue(name ?? string.Empty, out var report))
        {
            throw new NotFoundException("Report", name ?? string.Empty);
        }

        if (!actor.HasPermission(report.Permission))
        {
            throw new ForbiddenException("You may not see the data of this report.");
        }

        var (from, to) = Resolve(query);
        var rows = name switch
        {
            "devices" => await DevicesAsync(ct),
            "deployments" => await DeploymentsAsync(from, to, ct),
            "rollbacks" => await RollbacksAsync(from, to, ct),
            "approvals" => await ApprovalsAsync(from, to, ct),
            "ai-usage" => await UsageRowsAsync(query, ct),
            "reviews" => await ReviewsAsync(from, to, ct),
            _ => await AuditRowsAsync(from, to, ct),
        };
        await audit.WriteAsync(new AuditEntry("report.export", "Report", null, AuditOutcome.Success, new { Name = name, From = from, To = to, Rows = rows.Count - 1 }), ct);
        return rows;
    }

    private async Task<List<string?[]>> DevicesAsync(CancellationToken ct)
    {
        var data = await db.Devices.AsNoTracking().OrderBy(d => d.DeviceCode).Take(MaxRows)
            .Select(d => new { d.DeviceCode, d.Name, Class = d.DeviceClass.Code, Groups = d.GroupMappings.Select(m => m.Group.Name).ToList(), d.Location, d.Status, d.Health, d.AgentVersion, Model = d.CurrentModelVersion == null ? null : d.CurrentModelVersion.Model.Name, Version = d.CurrentModelVersion == null ? null : d.CurrentModelVersion.Version, d.LastSeenAt, d.RegisteredAt }).ToListAsync(ct);
        return [["device_code", "name", "class", "groups", "location", "status", "health", "agent_version", "model", "model_version", "last_seen_utc", "registered_utc"],
            .. data.Select(d => new[] { d.DeviceCode, d.Name, d.Class, string.Join("; ", d.Groups.Order(StringComparer.Ordinal)), d.Location, d.Status.ToString(), d.Health.ToString(), d.AgentVersion, d.Model, d.Version, Time(d.LastSeenAt), Time(d.RegisteredAt) })];
    }

    private async Task<List<string?[]>> DeploymentsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var data = await db.DeploymentCampaigns.AsNoTracking().Where(c => c.CreatedAt >= from && c.CreatedAt < to).OrderBy(c => c.CreatedAt).Take(MaxRows)
            .Select(c => new { c.Name, Model = c.ModelVersion.Model.Name, c.ModelVersion.Version, c.Status, c.CanaryPercent, Devices = c.Targets.Count, Healthy = c.Targets.Count(t => t.Status == TargetStatus.Healthy), c.CreatedAt, c.StartedAt, c.CompletedAt, c.FailureReason }).ToListAsync(ct);
        return [["name", "model", "version", "status", "canary_percent", "devices", "devices_healthy", "created_utc", "started_utc", "completed_utc", "duration_seconds", "failure_reason"],
            .. data.Select(c => new[] { c.Name, c.Model, c.Version, c.Status.ToString(), Text(c.CanaryPercent), Text(c.Devices), Text(c.Healthy), Time(c.CreatedAt), Time(c.StartedAt), Time(c.CompletedAt), Text((c.CompletedAt - c.StartedAt)?.TotalSeconds), c.FailureReason })];
    }

    private async Task<List<string?[]>> RollbacksAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var sla = await config.GetIntAsync(SystemConfigKeys.RollbackSlaSeconds, 120, ct);
        var data = await db.RollbackHistory.AsNoTracking().Where(r => r.DetectedAt >= from && r.DetectedAt < to).OrderBy(r => r.DetectedAt).Take(MaxRows)
            .Select(r => new { Campaign = r.Campaign.Name, r.TriggerType, r.TriggerReason, From = r.FromVersion.Version, To = r.ToVersion == null ? null : r.ToVersion.Version, r.DetectedAt, r.CompletedAt, r.DurationMs, r.DevicesTotal, r.DevicesRolledBack, r.DevicesFailed, r.Status }).ToListAsync(ct);
        return [["rollout", "trigger", "reason", "from_version", "to_version", "detected_utc", "completed_utc", "duration_seconds", "within_target", "devices", "restored", "failed", "status"],
            .. data.Select(r => new[] { r.Campaign, r.TriggerType.ToString(), r.TriggerReason, r.From, r.To, Time(r.DetectedAt), Time(r.CompletedAt), Text(r.DurationMs / 1000d), r.DurationMs is { } ms ? (ms <= sla * 1000 ? "yes" : "no") : null, Text(r.DevicesTotal), Text(r.DevicesRolledBack), Text(r.DevicesFailed), r.Status.ToString() })];
    }

    private async Task<List<string?[]>> ApprovalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var data = await ApprovalService.Project(db.ApprovalRequests.AsNoTracking().Where(a => a.RequestedAt >= from && a.RequestedAt < to).OrderBy(a => a.RequestedAt).Take(MaxRows)).ToListAsync(ct);
        return [["action", "summary", "status", "requested_by", "requested_utc", "request_comment", "decided_by", "decided_utc", "decision_comment"],
            .. data.Select(a => new[] { a.Action, a.Summary, a.Status.ToString(), a.RequestedByName, Time(a.RequestedAt), a.RequestComment, a.DecidedByName, Time(a.DecidedAt), a.DecisionComment })];
    }

    private async Task<List<string?[]>> UsageRowsAsync(ReportRangeQuery query, CancellationToken ct)
    {
        var usage = await AiUsageAsync(query, ct);
        return [["model", "version", "devices", "inferences", "failures", "anomalies", "latency_avg_ms", "raw_bytes", "uploaded_bytes", "edge_transfer_cost", "cloud_cost", "currency"],
            .. usage.Models.Select(m => new[] { m.ModelName, m.Version, Text(m.Devices), Text(m.Inferences), Text(m.Failures), Text(m.Anomalies), Text(m.LatencyAvgMs), Text(m.RawBytes), Text(m.UploadedBytes), Text(m.EdgeTransferCost), Text(m.CloudCost), usage.Currency })];
    }

    private async Task<List<string?[]>> ReviewsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var data = await db.AnomalyReviews.AsNoTracking().Where(r => r.WindowStart >= from && r.WindowStart < to).OrderBy(r => r.WindowStart).Take(MaxRows)
            .Select(r => new { r.Device.DeviceCode, Model = r.ModelVersion.Model.Name, r.ModelVersion.Version, r.WindowStart, r.WindowEnd, r.InferenceCount, r.AnomalyCount, r.MaxScore, r.Status, r.Note, r.ReviewedAt }).ToListAsync(ct);
        return [["device_code", "model", "version", "window_start_utc", "window_end_utc", "inferences", "anomalies", "max_score", "label", "note", "reviewed_utc"],
            .. data.Select(r => new[] { r.DeviceCode, r.Model, r.Version, Time(r.WindowStart), Time(r.WindowEnd), Text(r.InferenceCount), Text(r.AnomalyCount), Text(r.MaxScore), r.Status.ToString(), r.Note, Time(r.ReviewedAt) })];
    }

    private async Task<List<string?[]>> AuditRowsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var data = await db.AuditLogs.AsNoTracking().Where(a => a.OccurredAt >= from && a.OccurredAt < to).OrderByDescending(a => a.OccurredAt).Take(MaxRows)
            .Select(a => new { a.OccurredAt, a.ActorType, User = a.User == null ? null : a.User.Username, Device = a.Device == null ? null : a.Device.DeviceCode, a.Action, a.EntityType, a.EntityId, a.Outcome, a.IpAddress, a.RequestId }).ToListAsync(ct);
        return [["time_utc", "actor_type", "user", "device", "action", "entity_type", "entity_id", "outcome", "ip_address", "request_id"],
            .. data.Select(a => new[] { Time(a.OccurredAt), a.ActorType.ToString(), a.User, a.Device, a.Action, a.EntityType, a.EntityId?.ToString(), a.Outcome.ToString(), a.IpAddress, a.RequestId })];
    }

    private (DateTimeOffset From, DateTimeOffset To) Resolve(ReportRangeQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var to = (query.To ?? clock.GetUtcNow()).ToUniversalTime();
        var from = (query.From ?? to.AddDays(-30)).ToUniversalTime();
        if (from >= to || to - from > TimeSpan.FromDays(366))
        {
            throw new ValidationException([new ValidationFailure("from", "Choose a period of at most one year that starts before it ends.")]);
        }

        return (from, to);
    }

    private static decimal Cost(long bytes, decimal perGb) => (decimal)(bytes / GigaByte) * perGb;

    private static string? Time(DateTimeOffset? value) => value?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string? Text(IFormattable? value) => value?.ToString(null, CultureInfo.InvariantCulture);
}

public static class Csv
{
    /// <summary>One RFC 4180 line. Cells that a spreadsheet would run as a formula get a leading apostrophe.</summary>
    public static string Line(IEnumerable<string?> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        return string.Join(',', cells.Select(Cell)) + "\r\n";
    }

    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
