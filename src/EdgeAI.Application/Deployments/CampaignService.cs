using System.Linq.Expressions;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Approvals;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.Rules;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Deployments;

public interface ICampaignService
{
    Task<CampaignDto> CreateAsync(CreateCampaignRequest request, CancellationToken ct);
    Task<PagedResult<CampaignDto>> ListAsync(CampaignListQuery query, CancellationToken ct);
    Task<CampaignDto> GetAsync(Guid id, CancellationToken ct);
    Task<CampaignDto> UpdateAsync(Guid id, UpdateCampaignRequest request, CancellationToken ct);
    Task<ValidationReportDto> ValidateAsync(Guid id, CancellationToken ct);
    Task<CampaignDto> StartAsync(Guid id, CancellationToken ct);
    Task<CampaignDto> PromoteAsync(Guid id, CancellationToken ct);
    Task<CampaignDto> PauseAsync(Guid id, CancellationToken ct);
    Task<CampaignDto> ResumeAsync(Guid id, CancellationToken ct);
    Task<CampaignDto> CancelAsync(Guid id, CancellationToken ct);
    Task<CampaignDto> RollbackAsync(Guid id, RollbackRequest request, CancellationToken ct);
    Task<PagedResult<TargetDto>> ListTargetsAsync(Guid id, TargetListQuery query, CancellationToken ct);
    Task<TargetDto> RetryTargetAsync(Guid id, Guid targetId, CancellationToken ct);
    Task<IReadOnlyList<HistoryEntryDto>> HistoryAsync(Guid id, CancellationToken ct);
}

public interface IRollbackQueryService
{
    Task<PagedResult<RollbackRecordDto>> ListAsync(RollbackListQuery query, CancellationToken ct);
    Task<RollbackDetailDto> GetAsync(Guid id, CancellationToken ct);
}

public sealed class CampaignService(IEdgeAiDbContext db, IRolloutOrchestrator orchestrator, IApprovalGate approvals, ISystemConfigReader config, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : ICampaignService
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<DeploymentCampaign, object>>> Sortable = new Dictionary<string, Expression<Func<DeploymentCampaign, object>>>(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = c => c.Name,
        ["status"] = c => c.Status,
        ["createdAt"] = c => c.CreatedAt,
        ["startedAt"] = c => c.StartedAt!,
        ["completedAt"] = c => c.CompletedAt!,
    };

    public async Task<CampaignDto> CreateAsync(CreateCampaignRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var version = await LoadReleasedVersionAsync(request.ModelVersionId, ct);
        var groups = await LoadGroupsAsync(request.DeviceGroupIds, ct);
        var report = await BuildValidationAsync(null, version, groups.Select(g => g.Id).ToList(), request.CanaryPercent ?? await config.GetIntAsync(SystemConfigKeys.CampaignDefaultCanaryPercent, 10, ct), ct);
        EnsureCompatible(report);

        var now = clock.GetUtcNow();
        var campaign = new DeploymentCampaign
        {
            Name = request.Name.Trim(),
            Description = request.Description,
            ModelVersionId = version.Id,
            Status = request.ScheduledAt is null ? CampaignStatus.Draft : CampaignStatus.Scheduled,
            CanaryPercent = request.CanaryPercent ?? await config.GetIntAsync(SystemConfigKeys.CampaignDefaultCanaryPercent, 10, ct),
            HealthWindowSeconds = request.HealthWindowSeconds ?? await config.GetIntAsync(SystemConfigKeys.CampaignDefaultHealthWindowSeconds, 60, ct),
            MaxErrorRate = request.MaxErrorRate ?? await config.GetDecimalAsync(SystemConfigKeys.CampaignDefaultMaxErrorRate, 0.05m, ct),
            MaxP95LatencyMs = request.MaxP95LatencyMs ?? await config.GetIntAsync(SystemConfigKeys.CampaignDefaultMaxP95LatencyMs, 500, ct),
            MinInferenceSamples = request.MinInferenceSamples ?? await config.GetIntAsync(SystemConfigKeys.CampaignDefaultMinInferenceSamples, 20, ct),
            AutoRollback = request.AutoRollback,
            OfflineGraceMinutes = request.OfflineGraceMinutes ?? 30,
            ScheduledAt = request.ScheduledAt,
            OrganisationId = actor.OrganisationId ?? CommonOrganisation(groups),
            CreatedBy = actor.RequiredUserId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        foreach (var group in groups)
        {
            campaign.Groups.Add(new DeploymentCampaignGroup { DeviceGroupId = group.Id });
        }

        db.DeploymentCampaigns.Add(campaign);
        db.DeploymentHistory.Add(new DeploymentHistoryEntry
        {
            Campaign = campaign,
            EventType = DeploymentEvents.CampaignCreated,
            ToStatus = campaign.Status.ToString(),
            ActorType = actor.ActorType,
            ActorId = actor.UserId,
            Details = JsonDefaults.Serialize(new { Groups = groups.Select(g => g.Name), Devices = report.DeviceCount, report.CanaryCount }),
            OccurredAt = now,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.create", "DeploymentCampaign", campaign.Id, AuditOutcome.Success, new { campaign.Name, version.Version, Groups = groups.Select(g => g.Name) }), ct);
        return await GetAsync(campaign.Id, ct);
    }

    public async Task<PagedResult<CampaignDto>> ListAsync(CampaignListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.DeploymentCampaigns.AsNoTracking()
            .Include(c => c.ModelVersion).ThenInclude(v => v.Model)
            .Include(c => c.Groups).ThenInclude(g => g.DeviceGroup)
            .Include(c => c.Targets)
            .Include(c => c.Rollbacks)
            .AsQueryable();
        if (query.Status is { } status) q = q.Where(c => c.Status == status);
        if (query.ModelVersionId is { } vid) q = q.Where(c => c.ModelVersionId == vid);
        if (query.ModelId is { } mid) q = q.Where(c => c.ModelVersion.ModelId == mid);
        if (query.GroupId is { } gid) q = q.Where(c => c.Groups.Any(g => g.DeviceGroupId == gid));
        if (query.From is { } from) q = q.Where(c => c.CreatedAt >= from);
        if (query.To is { } to) q = q.Where(c => c.CreatedAt < to);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToUpperInvariant();
            q = q.Where(c => c.Name.ToUpper().Contains(s) || c.ModelVersion.Model.Name.ToUpper().Contains(s));
        }

        var page = await q.ApplySort(query, Sortable, x => x.OrderByDescending(c => c.CreatedAt)).ToPagedResultAsync(query, ct);
        var items = new List<CampaignDto>(page.Items.Count);
        foreach (var campaign in page.Items)
        {
            items.Add(await ToDtoAsync(campaign, ct));
        }

        return new PagedResult<CampaignDto>(items, page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<CampaignDto> GetAsync(Guid id, CancellationToken ct)
    {
        var campaign = await db.DeploymentCampaigns.AsNoTracking()
            .Include(c => c.ModelVersion).ThenInclude(v => v.Model)
            .Include(c => c.Groups).ThenInclude(g => g.DeviceGroup)
            .Include(c => c.Targets)
            .Include(c => c.Rollbacks)
            .SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("DeploymentCampaign", id);
        return await ToDtoAsync(campaign, ct);
    }

    public async Task<CampaignDto> UpdateAsync(Guid id, UpdateCampaignRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var campaign = await db.DeploymentCampaigns.Include(c => c.Groups).SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("DeploymentCampaign", id);
        if (!CampaignStateMachine.IsEditable(campaign.Status))
        {
            throw new InvalidStateTransitionException("DeploymentCampaign", campaign.Status.ToString(), "edit");
        }

        var version = await LoadReleasedVersionAsync(request.ModelVersionId, ct);
        var groups = await LoadGroupsAsync(request.DeviceGroupIds, ct);
        EnsureCompatible(await BuildValidationAsync(id, version, groups.Select(g => g.Id).ToList(), request.CanaryPercent, ct));

        var now = clock.GetUtcNow();
        campaign.Name = request.Name.Trim();
        campaign.Description = request.Description;
        campaign.ModelVersionId = version.Id;
        campaign.CanaryPercent = request.CanaryPercent;
        campaign.HealthWindowSeconds = request.HealthWindowSeconds;
        campaign.MaxErrorRate = request.MaxErrorRate;
        campaign.MaxP95LatencyMs = request.MaxP95LatencyMs;
        campaign.MinInferenceSamples = request.MinInferenceSamples;
        campaign.AutoRollback = request.AutoRollback;
        campaign.OfflineGraceMinutes = request.OfflineGraceMinutes;
        campaign.ScheduledAt = request.ScheduledAt;
        var newStatus = request.ScheduledAt is null ? CampaignStatus.Draft : CampaignStatus.Scheduled;
        if (newStatus != campaign.Status)
        {
            CampaignStateMachine.EnsureTransition(campaign.Status, newStatus);
            campaign.Status = newStatus;
        }

        campaign.UpdatedAt = now;
        campaign.OrganisationId = actor.OrganisationId ?? CommonOrganisation(groups);
        await approvals.InvalidateAsync(id, "The rollout was changed after the request.", ct);
        var wanted = groups.Select(g => g.Id).ToHashSet();
        foreach (var existing in campaign.Groups.Where(g => !wanted.Contains(g.DeviceGroupId)).ToList())
        {
            campaign.Groups.Remove(existing);
        }

        foreach (var gid in wanted.Where(w => campaign.Groups.All(g => g.DeviceGroupId != w)))
        {
            campaign.Groups.Add(new DeploymentCampaignGroup { CampaignId = campaign.Id, DeviceGroupId = gid });
        }

        db.DeploymentHistory.Add(new DeploymentHistoryEntry { CampaignId = campaign.Id, EventType = DeploymentEvents.CampaignUpdated, ToStatus = campaign.Status.ToString(), ActorType = actor.ActorType, ActorId = actor.UserId, OccurredAt = now });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.update", "DeploymentCampaign", id, AuditOutcome.Success, new { campaign.Name }), ct);
        return await GetAsync(id, ct);
    }

    public async Task<ValidationReportDto> ValidateAsync(Guid id, CancellationToken ct)
    {
        var campaign = await db.DeploymentCampaigns.AsNoTracking().Include(c => c.Groups).SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("DeploymentCampaign", id);
        var version = await db.ModelVersions.AsNoTracking().Include(v => v.CompatibleClasses).SingleAsync(v => v.Id == campaign.ModelVersionId, ct);
        return await BuildValidationAsync(id, version, campaign.Groups.Select(g => g.DeviceGroupId).ToList(), campaign.CanaryPercent, ct);
    }

    public async Task<CampaignDto> StartAsync(Guid id, CancellationToken ct)
    {
        await orchestrator.StartAsync(id, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CampaignDto> PromoteAsync(Guid id, CancellationToken ct)
    {
        await orchestrator.PromoteAsync(id, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CampaignDto> PauseAsync(Guid id, CancellationToken ct)
    {
        await orchestrator.PauseAsync(id, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CampaignDto> ResumeAsync(Guid id, CancellationToken ct)
    {
        await orchestrator.ResumeAsync(id, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CampaignDto> CancelAsync(Guid id, CancellationToken ct)
    {
        var campaign = await db.DeploymentCampaigns.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("DeploymentCampaign", id);
        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.Cancelled);
        var now = clock.GetUtcNow();
        var from = campaign.Status;
        campaign.Status = CampaignStatus.Cancelled;
        campaign.CompletedAt = now;
        campaign.UpdatedAt = now;
        await approvals.InvalidateAsync(id, "The rollout was cancelled.", ct);
        db.DeploymentHistory.Add(new DeploymentHistoryEntry { CampaignId = id, EventType = DeploymentEvents.CampaignCancelled, FromStatus = from.ToString(), ToStatus = campaign.Status.ToString(), ActorType = actor.ActorType, ActorId = actor.UserId, OccurredAt = now });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.cancel", "DeploymentCampaign", id, AuditOutcome.Success, null), ct);
        return await GetAsync(id, ct);
    }

    public async Task<CampaignDto> RollbackAsync(Guid id, RollbackRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await orchestrator.RollbackAsync(id, RollbackTrigger.Manual, request.Reason, ct);
        return await GetAsync(id, ct);
    }

    public async Task<PagedResult<TargetDto>> ListTargetsAsync(Guid id, TargetListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!await db.DeploymentCampaigns.AnyAsync(c => c.Id == id, ct))
        {
            throw new NotFoundException("DeploymentCampaign", id);
        }

        var q = db.DeploymentTargets.AsNoTracking().Include(t => t.Device).ThenInclude(d => d.DeviceClass).Where(t => t.CampaignId == id);
        if (query.Status is { } status) q = q.Where(t => t.Status == status);
        if (query.Wave is { } wave) q = q.Where(t => t.Wave == wave);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToUpperInvariant();
            q = q.Where(t => t.Device.DeviceCode.ToUpper().Contains(s) || t.Device.Name.ToUpper().Contains(s));
        }

        var page = await q.OrderBy(t => t.Wave).ThenBy(t => t.Device.DeviceCode).ToPagedResultAsync(query, ct);
        return new PagedResult<TargetDto>(page.Items.Select(ToDto).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<TargetDto> RetryTargetAsync(Guid id, Guid targetId, CancellationToken ct)
    {
        await orchestrator.RetryTargetAsync(id, targetId, ct);
        var target = await db.DeploymentTargets.AsNoTracking().Include(t => t.Device).ThenInclude(d => d.DeviceClass).SingleAsync(t => t.Id == targetId, ct);
        return ToDto(target);
    }

    public async Task<IReadOnlyList<HistoryEntryDto>> HistoryAsync(Guid id, CancellationToken ct)
    {
        if (!await db.DeploymentCampaigns.AnyAsync(c => c.Id == id, ct))
        {
            throw new NotFoundException("DeploymentCampaign", id);
        }

        var rows = await db.DeploymentHistory.AsNoTracking().Where(h => h.CampaignId == id).OrderBy(h => h.OccurredAt).ThenBy(h => h.Id).ToListAsync(ct);
        return rows.Select(h => new HistoryEntryDto(h.Id, h.CampaignId, h.TargetId, h.EventType, h.FromStatus, h.ToStatus, h.ActorType, h.ActorId, ParseJson(h.Details), h.OccurredAt)).ToList();
    }

    // ------------------------------------------------------------------ helpers

    private static Guid? CommonOrganisation(IReadOnlyList<DeviceGroup> groups) => groups.Select(g => g.OrganisationId).Distinct().ToList() is [var only] ? only : null;

    private async Task<ModelVersion> LoadReleasedVersionAsync(Guid versionId, CancellationToken ct)
    {
        var version = await db.ModelVersions.AsNoTracking().Include(v => v.CompatibleClasses).Include(v => v.Model).SingleOrDefaultAsync(v => v.Id == versionId, ct)
            ?? throw new NotFoundException("ModelVersion", versionId);
        if (version.Status != ModelVersionStatus.Released)
        {
            throw new BusinessRuleException("version_not_released", $"Model version {version.Version} is {version.Status}; only Released versions can be deployed.");
        }

        return version;
    }

    private async Task<List<DeviceGroup>> LoadGroupsAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        var groups = await db.DeviceGroups.AsNoTracking().Where(g => distinct.Contains(g.Id)).OrderBy(g => g.Name).ToListAsync(ct);
        var missing = distinct.Except(groups.Select(g => g.Id)).FirstOrDefault();
        if (missing != Guid.Empty)
        {
            throw new NotFoundException("DeviceGroup", missing);
        }

        return groups;
    }

    private async Task<ValidationReportDto> BuildValidationAsync(Guid? campaignId, ModelVersion version, IReadOnlyList<Guid> groupIds, int canaryPercent, CancellationToken ct)
    {
        var devices = await db.Devices.AsNoTracking().Include(d => d.DeviceClass)
            .Where(d => d.GroupMappings.Any(m => groupIds.Contains(m.GroupId)))
            .OrderBy(d => d.DeviceCode).ToListAsync(ct);
        var targeted = version.CompatibleClasses.Select(c => c.DeviceClassId).ToList();
        var offlineAfter = await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct);
        var now = clock.GetUtcNow();
        var rows = devices.Select(d =>
        {
            var verdict = CompatibilityRule.Evaluate(version, d.DeviceClass, targeted);
            return new DeviceValidationDto(d.Id, d.DeviceCode, d.Name, d.DeviceClass.Code, d.Status, d.CurrentModelVersionId, verdict.IsCompatible, verdict.Reason);
        }).ToList();
        // Same rule as the start of a rollout: maintenance and never-connected devices are skipped.
        var eligible = rows.Count(r => r.IsCompatible && r.Status is not (DeviceStatus.Maintenance or DeviceStatus.Registered));
        return new ValidationReportDto(
            campaignId,
            version.Id,
            rows.Count > 0 && rows.All(r => r.IsCompatible),
            rows.Count,
            rows.Count(r => !r.IsCompatible),
            rows.Count(r => r.Status == DeviceStatus.Maintenance),
            devices.Count(d => d.LastSeenAt == null || d.LastSeenAt < now.AddSeconds(-offlineAfter)),
            eligible == 0 ? 0 : CanaryPlanRule.CanaryCount(eligible, canaryPercent),
            rows);
    }

    private static void EnsureCompatible(ValidationReportDto report)
    {
        if (report.DeviceCount == 0)
        {
            throw new BusinessRuleException("no_targets", "The selected groups contain no devices.");
        }

        if (report.IncompatibleCount > 0)
        {
            var sample = report.Devices.Where(d => !d.IsCompatible).Take(10).Select(d => $"{d.DeviceCode}: {d.Reason}");
            throw new BusinessRuleException("incompatible_targets", $"{report.IncompatibleCount} device(s) cannot run this model version: " + string.Join("; ", sample));
        }
    }

    private async Task<CampaignDto> ToDtoAsync(DeploymentCampaign c, CancellationToken ct)
    {
        var waves = c.Targets.GroupBy(t => t.Wave).OrderBy(g => g.Key)
            .Select(g => new WaveSummaryDto(g.Key, g.Count(), g.GroupBy(t => t.Status).ToDictionary(s => s.Key.ToString(), s => s.Count())))
            .ToList();
        var health = await db.DeploymentHistory.AsNoTracking()
            .Where(h => h.CampaignId == c.Id && h.EventType == DeploymentEvents.HealthEvaluated)
            .OrderByDescending(h => h.OccurredAt).ThenByDescending(h => h.Id)
            .Select(h => h.Details).FirstOrDefaultAsync(ct);
        HealthSnapshotDto? latest = null;
        if (health is not null)
        {
            try
            {
                latest = JsonSerializer.Deserialize<HealthSnapshotDto>(health, JsonDefaults.Options);
            }
            catch (JsonException)
            {
                latest = null;
            }
        }

        return new CampaignDto(c.Id, c.Name, c.Description, c.ModelVersionId, c.ModelVersion.ModelId, c.ModelVersion.Model.Name, c.ModelVersion.Version, c.Status,
            c.CanaryPercent, c.HealthWindowSeconds, c.MaxErrorRate, c.MaxP95LatencyMs, c.MinInferenceSamples, c.AutoRollback, c.OfflineGraceMinutes,
            c.ScheduledAt, c.StartedAt, c.CanaryStartedAt, c.CanaryPassedAt, c.CompletedAt, c.FailureReason,
            c.Groups.Select(g => new CampaignGroupDto(g.DeviceGroupId, g.DeviceGroup?.Name ?? string.Empty)).OrderBy(g => g.Name).ToList(),
            c.Targets.Count, waves, latest,
            c.Rollbacks.OrderByDescending(r => r.StartedAt).Select(r => (Guid?)r.Id).FirstOrDefault(),
            c.CreatedBy, c.CreatedAt, c.UpdatedAt,
            await approvals.IsRequiredAsync(ct),
            await ApprovalService.Project(db.ApprovalRequests.AsNoTracking().Where(a => a.EntityId == c.Id && a.EntityType == ApprovalActions.CampaignEntity).OrderByDescending(a => a.RequestedAt).Take(1)).SingleOrDefaultAsync(ct));
    }

    internal static TargetDto ToDto(DeploymentTarget t) =>
        new(t.Id, t.CampaignId, t.DeviceId, t.Device.DeviceCode, t.Device.Name, t.Device.DeviceClass.Code, t.Wave, t.Status, t.PreviousVersionId, t.LastError, t.AttemptCount,
            t.NotifiedAt, t.InstalledAt, t.HealthyAt, t.FailedAt, t.RolledBackAt, t.HealthCheckLatencyMs, t.UpdatedAt);

    internal static JsonElement? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed class RollbackQueryService(IEdgeAiDbContext db, ISystemConfigReader config) : IRollbackQueryService
{
    public async Task<PagedResult<RollbackRecordDto>> ListAsync(RollbackListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.RollbackHistory.AsNoTracking().Include(r => r.Campaign).Include(r => r.FromVersion).Include(r => r.ToVersion).AsQueryable();
        if (query.Trigger is { } trigger) q = q.Where(r => r.TriggerType == trigger);
        if (query.Status is { } status) q = q.Where(r => r.Status == status);
        if (query.CampaignId is { } cid) q = q.Where(r => r.CampaignId == cid);
        var sla = await config.GetIntAsync(SystemConfigKeys.RollbackSlaSeconds, 120, ct);
        var page = await q.OrderByDescending(r => r.DetectedAt).ToPagedResultAsync(query, ct);
        return new PagedResult<RollbackRecordDto>(page.Items.Select(r => ToDto(r, sla)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<RollbackDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var record = await db.RollbackHistory.AsNoTracking().Include(r => r.Campaign).Include(r => r.FromVersion).Include(r => r.ToVersion).SingleOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new NotFoundException("RollbackRecord", id);
        var sla = await config.GetIntAsync(SystemConfigKeys.RollbackSlaSeconds, 120, ct);
        var targets = await db.DeploymentTargets.AsNoTracking().Include(t => t.Device).ThenInclude(d => d.DeviceClass)
            .Where(t => t.CampaignId == record.CampaignId && t.Status != TargetStatus.Pending)
            .OrderBy(t => t.Device.DeviceCode).ToListAsync(ct);
        return new RollbackDetailDto(ToDto(record, sla), targets.Select(CampaignService.ToDto).ToList());
    }

    internal static RollbackRecordDto ToDto(RollbackRecord r, int slaSeconds) =>
        new(r.Id, r.CampaignId, r.Campaign.Name, r.TriggerType, r.TriggerReason, r.FromVersionId, r.FromVersion.Version, r.ToVersionId, r.ToVersion?.Version,
            r.DetectedAt, r.StartedAt, r.CompletedAt, r.DurationMs, r.DevicesTotal, r.DevicesRolledBack, r.DevicesFailed, r.Status, r.InitiatedBy,
            slaSeconds, r.DurationMs is { } d ? d <= slaSeconds * 1000 : null);
}
