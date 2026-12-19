using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Constants;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Approvals;

public sealed record ApprovalDto(
    Guid Id, string Action, string EntityType, Guid EntityId, string Summary, ApprovalStatus Status,
    Guid RequestedBy, string RequestedByName, DateTimeOffset RequestedAt, string? RequestComment,
    Guid? DecidedBy, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionComment);

public sealed record SubmitApprovalRequest(string? Comment);

public sealed record ApprovalDecisionRequest(string? Comment);

public sealed record ApprovalListQuery : PagingQuery
{
    public ApprovalStatus? Status { get; init; }
}

public sealed class SubmitApprovalRequestValidator : AbstractValidator<SubmitApprovalRequest>
{
    public SubmitApprovalRequestValidator() => RuleFor(x => x.Comment).MaximumLength(1024);
}

public sealed class ApprovalDecisionRequestValidator : AbstractValidator<ApprovalDecisionRequest>
{
    public ApprovalDecisionRequestValidator() => RuleFor(x => x.Comment).MaximumLength(1024);
}

public static class ApprovalActions
{
    public const string StartDeployment = "deployment.start";
    public const string CampaignEntity = "DeploymentCampaign";
}

public interface IApprovalService
{
    Task<ApprovalDto> SubmitCampaignAsync(Guid campaignId, SubmitApprovalRequest request, CancellationToken ct);
    Task<PagedResult<ApprovalDto>> ListAsync(ApprovalListQuery query, CancellationToken ct);
    Task<ApprovalDto> DecideAsync(Guid id, bool approve, ApprovalDecisionRequest request, CancellationToken ct);
    Task<ApprovalDto> WithdrawAsync(Guid id, CancellationToken ct);
}

/// <summary>Asked by the rollout code before anything reaches a device.</summary>
public interface IApprovalGate
{
    Task<bool> IsRequiredAsync(CancellationToken ct);
    Task EnsureApprovedAsync(Guid campaignId, CancellationToken ct);
    /// <summary>The campaign changed or ended: an approval for the old content no longer counts. Saved by the caller.</summary>
    Task InvalidateAsync(Guid campaignId, string reason, CancellationToken ct);
}

public sealed class ApprovalService(IEdgeAiDbContext db, ISystemConfigReader config, INotificationPublisher notifications, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IApprovalService, IApprovalGate
{
    public Task<bool> IsRequiredAsync(CancellationToken ct) => config.GetBoolAsync(SystemConfigKeys.ApprovalDeploymentsRequired, true, ct);

    public async Task EnsureApprovedAsync(Guid campaignId, CancellationToken ct)
    {
        if (await IsRequiredAsync(ct)
            && !await IsAutomaticDeviceModelAsync(campaignId, ct)
            && !await db.ApprovalRequests.AnyAsync(a => a.EntityId == campaignId && a.EntityType == ApprovalActions.CampaignEntity && a.Status == ApprovalStatus.Approved, ct))
        {
            throw new BusinessRuleException("approval_required", "This rollout must be approved by a second person before it can start.");
        }
    }

    /// <summary>
    /// The one exception to the second person: the rollout of a model a device trained on its own readings, to that device alone, after
    /// it passed its tests on the device and on the platform, while training.auto_deploy_device_models is on. Health checks and automatic
    /// rollback still apply. Shared models and anything a person prepares need the approval as usual.
    /// </summary>
    private async Task<bool> IsAutomaticDeviceModelAsync(Guid campaignId, CancellationToken ct) =>
        await config.GetBoolAsync(SystemConfigKeys.TrainingAutoDeployDeviceModels, true, ct)
        && await db.TrainingRuns.AnyAsync(r => r.CampaignId == campaignId && r.Scope == TrainingScope.Device && r.TrainedOn == TrainingLocation.Device, ct);

    public async Task InvalidateAsync(Guid campaignId, string reason, CancellationToken ct)
    {
        var open = await db.ApprovalRequests.SingleOrDefaultAsync(a => a.EntityId == campaignId && a.EntityType == ApprovalActions.CampaignEntity && (a.Status == ApprovalStatus.Pending || a.Status == ApprovalStatus.Approved), ct);
        if (open is not null)
        {
            open.Status = ApprovalStatus.Withdrawn;
            open.DecisionComment = reason;
        }
    }

    public async Task<ApprovalDto> SubmitCampaignAsync(Guid campaignId, SubmitApprovalRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var campaign = await db.DeploymentCampaigns.Include(c => c.ModelVersion).ThenInclude(v => v.Model).Include(c => c.Groups).ThenInclude(g => g.DeviceGroup)
            .SingleOrDefaultAsync(c => c.Id == campaignId, ct) ?? throw new NotFoundException("DeploymentCampaign", campaignId);
        if (!CampaignStateMachine.IsEditable(campaign.Status))
        {
            throw new InvalidStateTransitionException("DeploymentCampaign", campaign.Status.ToString(), "submit for approval");
        }

        if (await db.ApprovalRequests.AnyAsync(a => a.EntityId == campaignId && a.EntityType == ApprovalActions.CampaignEntity && (a.Status == ApprovalStatus.Pending || a.Status == ApprovalStatus.Approved), ct))
        {
            throw new ConflictException("This rollout is already waiting for a decision or approved.");
        }

        var groupIds = campaign.Groups.Select(g => g.DeviceGroupId).ToList();
        var devices = await db.Devices.CountAsync(d => d.GroupMappings.Any(m => groupIds.Contains(m.GroupId)), ct);
        var now = clock.GetUtcNow();
        var approval = new ApprovalRequest
        {
            Action = ApprovalActions.StartDeployment,
            EntityType = ApprovalActions.CampaignEntity,
            EntityId = campaign.Id,
            Summary = $"{campaign.Name}: {campaign.ModelVersion.Model.Name} {campaign.ModelVersion.Version} to {devices} device(s) in {string.Join(", ", campaign.Groups.Select(g => g.DeviceGroup.Name).Order())}; first {campaign.CanaryPercent}%, watched for {campaign.HealthWindowSeconds} s, automatic rollback {(campaign.AutoRollback ? "on" : "OFF")}",
            RequestedBy = actor.RequiredUserId,
            RequestedAt = now,
            RequestComment = Clean(request.Comment),
            OrganisationId = campaign.OrganisationId,
        };
        db.ApprovalRequests.Add(approval);
        AddHistory(campaign.Id, DeploymentEvents.ApprovalRequested, approval, now);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("approval.request", ApprovalActions.CampaignEntity, campaign.Id, AuditOutcome.Success, new { approval.Id, approval.Summary }), ct);
        await notifications.PublishAsync(new NotificationDraft("approval.requested", NotificationSeverity.Info, $"Approval needed: {campaign.Name}", approval.Summary, ApprovalActions.CampaignEntity, campaign.Id), ct);
        return await GetAsync(approval.Id, ct);
    }

    public async Task<PagedResult<ApprovalDto>> ListAsync(ApprovalListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.ApprovalRequests.AsNoTracking();
        if (query.Status is { } status) q = q.Where(a => a.Status == status);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToUpperInvariant();
            q = q.Where(a => a.Summary.ToUpper().Contains(s));
        }

        return await Project(q.OrderByDescending(a => a.RequestedAt)).ToPagedResultAsync(query, ct);
    }

    public async Task<ApprovalDto> DecideAsync(Guid id, bool approve, ApprovalDecisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var approval = await db.ApprovalRequests.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("ApprovalRequest", id);
        if (approval.Status != ApprovalStatus.Pending)
        {
            throw new InvalidStateTransitionException("ApprovalRequest", approval.Status.ToString(), approve ? "Approved" : "Rejected");
        }

        var userId = actor.RequiredUserId;
        var createdBy = await db.DeploymentCampaigns.Where(c => c.Id == approval.EntityId).Select(c => (Guid?)c.CreatedBy).SingleOrDefaultAsync(ct);
        if (approval.RequestedBy == userId || createdBy == userId)
        {
            await audit.WriteAsync(new AuditEntry("approval.decide", approval.EntityType, approval.EntityId, AuditOutcome.Denied, new { approval.Id, Reason = "own request" }), ct);
            throw new BusinessRuleException("four_eyes", "You prepared this rollout yourself; another person must decide.");
        }

        var comment = Clean(request.Comment);
        if (!approve && comment is null)
        {
            throw new ValidationException([new FluentValidation.Results.ValidationFailure("comment", "Say why the rollout is rejected.")]);
        }

        var now = clock.GetUtcNow();
        approval.Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        approval.DecidedBy = userId;
        approval.DecidedAt = now;
        approval.DecisionComment = comment;
        AddHistory(approval.EntityId, approve ? DeploymentEvents.ApprovalGranted : DeploymentEvents.ApprovalRejected, approval, now);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(approve ? "approval.approve" : "approval.reject", approval.EntityType, approval.EntityId, AuditOutcome.Success, new { approval.Id, comment }), ct);
        await notifications.PublishAsync(new NotificationDraft(approve ? "approval.approved" : "approval.rejected", approve ? NotificationSeverity.Info : NotificationSeverity.Warning,
            approve ? "Rollout approved" : "Rollout rejected", comment is null ? approval.Summary : $"{approval.Summary}. {comment}", approval.EntityType, approval.EntityId, approval.RequestedBy), ct);
        return await GetAsync(id, ct);
    }

    public async Task<ApprovalDto> WithdrawAsync(Guid id, CancellationToken ct)
    {
        var approval = await db.ApprovalRequests.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("ApprovalRequest", id);
        if (approval.Status != ApprovalStatus.Pending)
        {
            throw new InvalidStateTransitionException("ApprovalRequest", approval.Status.ToString(), nameof(ApprovalStatus.Withdrawn));
        }

        if (approval.RequestedBy != actor.RequiredUserId)
        {
            throw new ForbiddenException("Only the person who asked can withdraw the request.");
        }

        approval.Status = ApprovalStatus.Withdrawn;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("approval.withdraw", approval.EntityType, approval.EntityId, AuditOutcome.Success, new { approval.Id }), ct);
        return await GetAsync(id, ct);
    }

    private async Task<ApprovalDto> GetAsync(Guid id, CancellationToken ct) => await Project(db.ApprovalRequests.AsNoTracking().Where(a => a.Id == id)).SingleAsync(ct);

    private void AddHistory(Guid campaignId, string eventType, ApprovalRequest approval, DateTimeOffset now) =>
        db.DeploymentHistory.Add(new DeploymentHistoryEntry
        {
            CampaignId = campaignId, EventType = eventType, ActorType = actor.ActorType, ActorId = actor.UserId, OccurredAt = now,
            Details = JsonDefaults.Serialize(new { ApprovalId = approval.Id, Comment = approval.DecisionComment ?? approval.RequestComment }),
        });

    private static string? Clean(string? comment) => string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();

    internal static IQueryable<ApprovalDto> Project(IQueryable<ApprovalRequest> q) => q.Select(a => new ApprovalDto(
        a.Id, a.Action, a.EntityType, a.EntityId, a.Summary, a.Status, a.RequestedBy, a.RequestedByUser.FullName, a.RequestedAt, a.RequestComment,
        a.DecidedBy, a.DecidedByUser == null ? null : a.DecidedByUser.FullName, a.DecidedAt, a.DecisionComment));
}
