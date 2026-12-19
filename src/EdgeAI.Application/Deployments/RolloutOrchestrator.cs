using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Approvals;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.Rules;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.Application.Deployments;

/// <summary>
/// Drives campaigns through the rollout state machine: snapshots targets, commands waves, evaluates canary health,
/// promotes, fails, rolls back and completes. Called reactively (after a device progress report, after operator
/// actions) and periodically by the rollout worker for time-based decisions (health window, offline grace, schedules).
/// </summary>
public interface IRolloutOrchestrator
{
    Task StartAsync(Guid campaignId, CancellationToken ct);
    Task PromoteAsync(Guid campaignId, CancellationToken ct);
    Task PauseAsync(Guid campaignId, CancellationToken ct);
    Task ResumeAsync(Guid campaignId, CancellationToken ct);
    Task<Guid> RollbackAsync(Guid campaignId, RollbackTrigger trigger, string reason, CancellationToken ct);
    Task RetryTargetAsync(Guid campaignId, Guid targetId, CancellationToken ct);

    /// <summary>Re-evaluates one campaign (health, dispatch, completion). Safe to call often; concurrency conflicts are logged and retried on the next tick.</summary>
    Task EvaluateAsync(Guid campaignId, CancellationToken ct);

    /// <summary>Starts due scheduled campaigns and evaluates every active one. Returns the number of campaigns touched.</summary>
    Task<int> TickAsync(CancellationToken ct);
}

public static class DeploymentEvents
{
    public const string CampaignCreated = "campaign.created";
    public const string CampaignUpdated = "campaign.updated";
    public const string ApprovalRequested = "campaign.approval_requested";
    public const string ApprovalGranted = "campaign.approved";
    public const string ApprovalRejected = "campaign.approval_rejected";
    public const string CampaignStarted = "campaign.started";
    public const string CanaryStarted = "campaign.canary_started";
    public const string CampaignPromoted = "campaign.promoted";
    public const string CampaignPaused = "campaign.paused";
    public const string CampaignResumed = "campaign.resumed";
    public const string CampaignCancelled = "campaign.cancelled";
    public const string CampaignFailed = "campaign.failed";
    public const string CampaignSucceeded = "campaign.succeeded";
    public const string RollbackStarted = "campaign.rollback_started";
    public const string RollbackCompleted = "campaign.rollback_completed";
    public const string HealthEvaluated = "health.evaluated";
    public const string TargetNotified = "target.notified";
    public const string TargetSkipped = "target.skipped";
    public const string TargetRetried = "target.retried";
    public const string TargetRollbackSent = "target.rollback_sent";
    public const string TargetProgress = "target.progress";
    /// <summary>A device skipped while offline asked for its target after the campaign succeeded and is installing the version now.</summary>
    public const string TargetCatchUp = "target.catch_up";
    /// <summary>A device that had installed the version reports that it runs no model any more and is sent the version again.</summary>
    public const string TargetRestore = "target.restore";
}

public sealed class RolloutOrchestrator(
    IEdgeAiDbContext db,
    ICommandPublisher commands,
    IObjectStorage storage,
    ICampaignEventBus events,
    INotificationPublisher notifications,
    ISystemConfigReader config,
    IApprovalGate approvals,
    IOptions<AgentEndpointOptions> endpoints,
    ICurrentActor actor,
    IAuditWriter audit,
    TimeProvider clock,
    ILogger<RolloutOrchestrator> logger) : IRolloutOrchestrator
{
    /// <summary>An acknowledgement missing for this long triggers a re-send (lost message, device reconnected). Commands are idempotent on the agent.</summary>
    private static readonly TimeSpan ResendAfter = TimeSpan.FromSeconds(20);

    /// <summary>Commands are published only after the state they belong to is committed, so a fast device can never report before its target says Notified.</summary>
    private readonly List<(Guid DeviceId, DeviceCommand Command)> _outbox = [];

    /// <summary>Alerts wait for the commit too: the publisher saves on the same context and must not persist a half-finished transition.</summary>
    private readonly List<NotificationDraft> _alerts = [];

    private async Task CommitAsync(CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        foreach (var (deviceId, command) in _outbox)
        {
            try
            {
                await commands.PublishAsync(deviceId, command, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Command {Type} for device {DeviceId} was not published; it is re-sent after {Delay}", command.Type, deviceId, ResendAfter);
            }
        }

        _outbox.Clear();
        var alerts = _alerts.ToList();
        _alerts.Clear();
        foreach (var alert in alerts)
        {
            await notifications.PublishAsync(alert, ct);
        }
    }

    // ------------------------------------------------------------------ operator actions

    public async Task StartAsync(Guid campaignId, CancellationToken ct)
    {
        var campaign = await LoadAsync(campaignId, ct);
        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.InProgress);
        await approvals.EnsureApprovedAsync(campaignId, ct);
        var now = clock.GetUtcNow();

        var version = campaign.ModelVersion;
        if (version.Status != ModelVersionStatus.Released)
        {
            throw new BusinessRuleException("version_not_released", $"Model version {version.Version} is {version.Status}; only Released versions can be deployed.");
        }

        var package = await db.ModelPackages.AsNoTracking().SingleOrDefaultAsync(p => p.ModelVersionId == version.Id && p.IsCurrent, ct)
            ?? throw new BusinessRuleException("no_package", "The model version has no current package.");

        var groupIds = campaign.Groups.Select(g => g.DeviceGroupId).ToList();
        var devices = await db.Devices.Include(d => d.DeviceClass)
            .Where(d => d.GroupMappings.Any(m => groupIds.Contains(m.GroupId)))
            .OrderBy(d => d.DeviceCode)
            .ToListAsync(ct);
        if (devices.Count == 0)
        {
            throw new BusinessRuleException("no_targets", "The selected groups contain no devices.");
        }

        var targetedClasses = version.CompatibleClasses.Select(c => c.DeviceClassId).ToList();
        var incompatible = devices
            .Select(d => (Device: d, Verdict: CompatibilityRule.Evaluate(version, d.DeviceClass, targetedClasses)))
            .Where(x => !x.Verdict.IsCompatible)
            .ToList();
        if (incompatible.Count > 0)
        {
            throw new BusinessRuleException("incompatible_targets", "Incompatible devices: " + string.Join("; ", incompatible.Take(10).Select(x => $"{x.Device.DeviceCode}: {x.Verdict.Reason}")));
        }

        var deviceIds = devices.Select(d => d.Id).ToList();
        var busy = await db.DeploymentTargets.AsNoTracking()
            .Where(t => t.CampaignId != campaign.Id && deviceIds.Contains(t.DeviceId)
                && (t.Campaign.Status == CampaignStatus.InProgress || t.Campaign.Status == CampaignStatus.Canary || t.Campaign.Status == CampaignStatus.Paused || t.Campaign.Status == CampaignStatus.RollingBack))
            .Select(t => new { t.Device.DeviceCode, t.Campaign.Name }).FirstOrDefaultAsync(ct);
        if (busy is not null)
        {
            throw new BusinessRuleException("device_busy", $"Device {busy.DeviceCode} is already part of the active campaign '{busy.Name}'.");
        }

        if (campaign.Targets.Count > 0)
        {
            db.DeploymentTargets.RemoveRange(campaign.Targets); // a Scheduled campaign re-snapshots at start
            campaign.Targets.Clear();
        }

        var eligible = new List<(Device Device, DeploymentTarget Target)>();
        foreach (var device in devices)
        {
            var target = new DeploymentTarget
            {
                CampaignId = campaign.Id,
                DeviceId = device.Id,
                PreviousVersionId = device.CurrentModelVersionId,
                Wave = DeploymentWave.Full,
                Status = device.Status is DeviceStatus.Maintenance or DeviceStatus.Registered ? TargetStatus.Skipped : TargetStatus.Pending,
                LastError = device.Status switch
                {
                    DeviceStatus.Maintenance => "Device in maintenance when the campaign started.",
                    DeviceStatus.Registered => "Device has not connected yet: its agent was never started.",
                    _ => null,
                },
                UpdatedAt = now,
            };
            campaign.Targets.Add(target);
            if (target.Status == TargetStatus.Pending)
            {
                eligible.Add((device, target));
            }
        }

        if (eligible.Count == 0)
        {
            throw new BusinessRuleException("no_eligible_targets", "Every device in the selected groups is in maintenance.");
        }

        foreach (var (_, target) in CanaryPlanRule.SelectCanary(eligible, campaign.CanaryPercent, x => x.Device.DeviceClassId, x => x.Device.DeviceCode))
        {
            target.Wave = DeploymentWave.Canary;
        }

        var from = campaign.Status;
        campaign.Status = CampaignStatus.InProgress;
        campaign.StartedAt = now;
        campaign.UpdatedAt = now;
        AddHistory(campaign, null, DeploymentEvents.CampaignStarted, from, campaign.Status, new
        {
            Targets = campaign.Targets.Count,
            Canary = campaign.Targets.Count(t => t.Wave == DeploymentWave.Canary),
            Skipped = campaign.Targets.Count(t => t.Status == TargetStatus.Skipped),
            package.PackageSha256,
        }, now);

        await DispatchWaveAsync(campaign, DeploymentWave.Canary, package, now, ct);
        campaign.Status = CampaignStatus.Canary;
        campaign.CanaryStartedAt = now;
        AddHistory(campaign, null, DeploymentEvents.CanaryStarted, CampaignStatus.InProgress, CampaignStatus.Canary, new { Notified = campaign.Targets.Count(t => t.Wave == DeploymentWave.Canary && t.Status == TargetStatus.Notified) }, now);
        await CommitAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.start", "DeploymentCampaign", campaign.Id, AuditOutcome.Success, new { campaign.Name, Targets = campaign.Targets.Count }), ct);
        PublishCampaign(campaign, now);
        await EvaluateAsync(campaign.Id, ct); // a canary of zero reachable targets or no window needed is decided immediately
    }

    public async Task PromoteAsync(Guid campaignId, CancellationToken ct)
    {
        var campaign = await LoadAsync(campaignId, ct);
        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.InProgress);
        if (campaign.Status != CampaignStatus.Canary)
        {
            throw new InvalidStateTransitionException("DeploymentCampaign", campaign.Status.ToString(), "InProgress (promote)");
        }

        var now = clock.GetUtcNow();
        PromoteCore(campaign, "Manual promotion by operator.", now);
        await CommitAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.promote", "DeploymentCampaign", campaign.Id, AuditOutcome.Success, null), ct);
        PublishCampaign(campaign, now);
        await EvaluateAsync(campaign.Id, ct);
    }

    public async Task PauseAsync(Guid campaignId, CancellationToken ct)
    {
        var campaign = await LoadAsync(campaignId, ct);
        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.Paused);
        var now = clock.GetUtcNow();
        var from = campaign.Status;
        campaign.Status = CampaignStatus.Paused;
        campaign.UpdatedAt = now;
        AddHistory(campaign, null, DeploymentEvents.CampaignPaused, from, campaign.Status, null, now);
        await CommitAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.pause", "DeploymentCampaign", campaign.Id, AuditOutcome.Success, null), ct);
        PublishCampaign(campaign, now);
    }

    public async Task ResumeAsync(Guid campaignId, CancellationToken ct)
    {
        var campaign = await LoadAsync(campaignId, ct);
        if (campaign.Status != CampaignStatus.Paused)
        {
            throw new InvalidStateTransitionException("DeploymentCampaign", campaign.Status.ToString(), "resume");
        }

        var now = clock.GetUtcNow();
        var to = campaign.CanaryPassedAt is null && campaign.CanaryStartedAt is not null ? CampaignStatus.Canary : CampaignStatus.InProgress;
        CampaignStateMachine.EnsureTransition(campaign.Status, to);
        campaign.Status = to;
        campaign.UpdatedAt = now;
        AddHistory(campaign, null, DeploymentEvents.CampaignResumed, CampaignStatus.Paused, to, null, now);
        await CommitAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.resume", "DeploymentCampaign", campaign.Id, AuditOutcome.Success, null), ct);
        PublishCampaign(campaign, now);
        await EvaluateAsync(campaign.Id, ct);
    }

    public async Task<Guid> RollbackAsync(Guid campaignId, RollbackTrigger trigger, string reason, CancellationToken ct)
    {
        var campaign = await LoadAsync(campaignId, ct);
        var now = clock.GetUtcNow();
        var superseded = campaign.Targets.FirstOrDefault(t => t.Status == TargetStatus.Healthy && t.Device.CurrentModelVersionId is { } current && current != campaign.ModelVersionId);
        if (superseded is not null)
        {
            throw new BusinessRuleException("superseded", $"Device {superseded.Device.DeviceCode} already runs a newer deployment; roll that campaign back instead.");
        }

        var id = StartRollback(campaign, trigger, reason, detectedAt: now, now);
        await CommitAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.rollback", "DeploymentCampaign", campaign.Id, AuditOutcome.Success, new { trigger, reason, RollbackId = id }), ct);
        PublishCampaign(campaign, now);
        await EvaluateAsync(campaign.Id, ct);
        return id;
    }

    public async Task RetryTargetAsync(Guid campaignId, Guid targetId, CancellationToken ct)
    {
        var campaign = await LoadAsync(campaignId, ct);
        if (campaign.Status is not (CampaignStatus.InProgress or CampaignStatus.Canary))
        {
            throw new InvalidStateTransitionException("DeploymentCampaign", campaign.Status.ToString(), "retry target");
        }

        var target = campaign.Targets.SingleOrDefault(t => t.Id == targetId) ?? throw new NotFoundException("DeploymentTarget", targetId);
        if (target.Status is not (TargetStatus.Failed or TargetStatus.Skipped))
        {
            throw new InvalidStateTransitionException("DeploymentTarget", target.Status.ToString(), "Notified (retry)");
        }

        if (campaign.Status == CampaignStatus.Canary && target.Wave == DeploymentWave.Full)
        {
            throw new BusinessRuleException("wave_not_active", "Full-wave targets are commanded after the canary passes.");
        }

        var now = clock.GetUtcNow();
        var package = await CurrentPackageAsync(campaign.ModelVersionId, ct);
        var from = target.Status;
        await SendDeployAsync(campaign, target, package, now, ct);
        AddHistory(campaign, target, DeploymentEvents.TargetRetried, from, target.Status, null, now);
        await CommitAsync(ct);
        await audit.WriteAsync(new AuditEntry("deployment.target.retry", "DeploymentTarget", target.Id, AuditOutcome.Success, new { CampaignId = campaign.Id, target.DeviceId }), ct);
        PublishTarget(campaign, target, now);
    }

    // ------------------------------------------------------------------ evaluation

    public async Task<int> TickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var touched = 0;
        // A scheduled campaign whose time has come but whose approval is missing waits; it starts once approved.
        var approvalRequired = await approvals.IsRequiredAsync(ct);
        var due = await db.DeploymentCampaigns.AsNoTracking()
            .Where(c => c.Status == CampaignStatus.Scheduled && c.ScheduledAt != null && c.ScheduledAt <= now)
            .Where(c => !approvalRequired || db.ApprovalRequests.Any(a => a.EntityId == c.Id && a.Status == ApprovalStatus.Approved))
            .Select(c => c.Id).ToListAsync(ct);
        foreach (var id in due)
        {
            touched++;
            try
            {
                await StartAsync(id, ct);
            }
            catch (Exception ex) when (ex is DomainException or DbUpdateException or NotFoundException)
            {
                logger.LogWarning(ex, "Scheduled campaign {CampaignId} could not start", id);
                _outbox.Clear();
                _alerts.Clear();
                db.ClearTracking();
                await MarkFailedQuietlyAsync(id, "Scheduled start failed: " + ex.Message, ct);
            }
        }

        var active = await db.DeploymentCampaigns.AsNoTracking()
            .Where(c => c.Status == CampaignStatus.InProgress || c.Status == CampaignStatus.Canary || c.Status == CampaignStatus.RollingBack)
            .Select(c => c.Id).ToListAsync(ct);
        foreach (var id in active)
        {
            touched++;
            await EvaluateAsync(id, ct);
        }

        return touched;
    }

    public async Task EvaluateAsync(Guid campaignId, CancellationToken ct)
    {
        db.ClearTracking();
        try
        {
            var campaign = await LoadAsync(campaignId, ct);
            var now = clock.GetUtcNow();
            switch (campaign.Status)
            {
                case CampaignStatus.Canary:
                    await EvaluateCanaryAsync(campaign, now, ct);
                    break;
                case CampaignStatus.InProgress:
                    await EvaluateFullWaveAsync(campaign, now, ct);
                    break;
                case CampaignStatus.RollingBack:
                    await EvaluateRollbackAsync(campaign, now, ct);
                    break;
                default:
                    return;
            }

            await CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _outbox.Clear();
            _alerts.Clear();
            db.ClearTracking();
            logger.LogWarning(ex, "Campaign {CampaignId} changed concurrently during evaluation; the next tick retries", campaignId);
        }
    }

    private async Task EvaluateCanaryAsync(DeploymentCampaign campaign, DateTimeOffset now, CancellationToken ct)
    {
        await ResendUnacknowledgedAsync(campaign, await CurrentPackageAsync(campaign.ModelVersionId, ct), now, ct);
        await ApplyOfflineGraceAsync(campaign, now, ct);
        var canary = campaign.Targets.Where(t => t.Wave == DeploymentWave.Canary && t.Status != TargetStatus.Skipped).ToList();
        if (canary.Count == 0)
        {
            await FailAsync(campaign, "No canary target could be reached before the offline grace expired.", now, ct);
            return;
        }

        var snapshot = await HealthSnapshotAsync(campaign, canary, now, ct);
        await RecordHealthAsync(campaign, snapshot, now, ct);
        switch (snapshot.Verdict)
        {
            case HealthVerdict.Pass:
                PromoteCore(campaign, snapshot.Reason, now);
                await EvaluateFullWaveAsync(campaign, now, ct);
                break;
            case HealthVerdict.Fail:
                await FailAsync(campaign, snapshot.Reason, now, ct);
                break;
        }
    }

    private async Task EvaluateFullWaveAsync(DeploymentCampaign campaign, DateTimeOffset now, CancellationToken ct)
    {
        var package = await CurrentPackageAsync(campaign.ModelVersionId, ct);
        await DispatchWaveAsync(campaign, DeploymentWave.Full, package, now, ct);
        await ResendUnacknowledgedAsync(campaign, package, now, ct);
        await ApplyOfflineGraceAsync(campaign, now, ct);

        var targets = campaign.Targets;
        var failed = targets.Count(t => t.Status == TargetStatus.Failed);
        if (failed > 0 && campaign.AutoRollback)
        {
            // Fail fast: stop before more devices install a version that already broke one of them.
            await FailAsync(campaign, $"{failed} target(s) failed during the full wave.", now, ct);
            return;
        }

        if (targets.All(t => TargetStateMachine.IsSettled(t.Status)))
        {
            var healthy = targets.Count(t => t.Status == TargetStatus.Healthy);
            if (failed == 0 && healthy > 0)
            {
                CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.Successful);
                var from = campaign.Status;
                campaign.Status = CampaignStatus.Successful;
                campaign.CompletedAt = now;
                campaign.UpdatedAt = now;
                AddHistory(campaign, null, DeploymentEvents.CampaignSucceeded, from, campaign.Status, new { Healthy = healthy, Skipped = targets.Count(t => t.Status == TargetStatus.Skipped) }, now);
                _alerts.Add(new NotificationDraft("deployment.succeeded", NotificationSeverity.Info, $"Campaign '{campaign.Name}' completed",
                    $"{healthy} device(s) are running {campaign.ModelVersion.Model.Name} {campaign.ModelVersion.Version}.", "DeploymentCampaign", campaign.Id));
                PublishCampaign(campaign, now);
            }
            else
            {
                await FailAsync(campaign, failed > 0 ? $"{failed} target(s) failed." : "No target reached a healthy state.", now, ct);
            }
        }
    }

    private async Task EvaluateRollbackAsync(DeploymentCampaign campaign, DateTimeOffset now, CancellationToken ct)
    {
        var record = campaign.Rollbacks.Where(r => r.Status == RollbackStatus.InProgress).OrderByDescending(r => r.StartedAt).FirstOrDefault();
        if (record is null)
        {
            return;
        }

        var pending = campaign.Targets.Where(t => IsAwaitingRollback(t, record)).ToList();
        var graceExpired = now - record.StartedAt > TimeSpan.FromMinutes(Math.Max(1, campaign.OfflineGraceMinutes));
        if (pending.Count > 0 && !graceExpired)
        {
            foreach (var target in pending.Where(t => now - t.UpdatedAt >= ResendAfter))
            {
                QueueRollback(campaign, target, record.TriggerReason, now);
            }

            return;
        }

        foreach (var target in pending)
        {
            target.Status = TargetStatus.Failed;
            target.FailedAt = now;
            target.LastError = "Rollback not acknowledged before the offline grace expired.";
            target.UpdatedAt = now;
            ReleaseDevice(target.Device, online: false, now);
            AddHistory(campaign, target, DeploymentEvents.TargetProgress, null, TargetStatus.Failed, new { Reason = target.LastError }, now);
        }

        record.DevicesRolledBack = campaign.Targets.Count(t => t.Status == TargetStatus.RolledBack);
        record.DevicesFailed = campaign.Targets.Count(t => t.Status == TargetStatus.Failed && t.FailedAt > record.StartedAt);
        record.CompletedAt = now;
        record.DurationMs = (int)Math.Min(int.MaxValue, (now - record.DetectedAt).TotalMilliseconds);
        record.Status = record.DevicesFailed == 0 ? RollbackStatus.Completed
            : record.DevicesRolledBack > 0 ? RollbackStatus.PartiallyCompleted
            : RollbackStatus.Failed;

        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.RolledBack);
        campaign.Status = CampaignStatus.RolledBack;
        campaign.CompletedAt = now;
        campaign.UpdatedAt = now;
        AddHistory(campaign, null, DeploymentEvents.RollbackCompleted, CampaignStatus.RollingBack, campaign.Status, new { RollbackId = record.Id, record.DurationMs, record.DevicesRolledBack, record.DevicesFailed, record.Status }, now);

        var sla = await config.GetIntAsync(SystemConfigKeys.RollbackSlaSeconds, 120, ct);
        var seconds = record.DurationMs / 1000.0;
        var severity = record.Status == RollbackStatus.Completed ? (record.TriggerType == RollbackTrigger.Auto ? NotificationSeverity.Warning : NotificationSeverity.Info) : NotificationSeverity.Critical;
        _alerts.Add(new NotificationDraft("deployment.rolled_back", severity,
            $"Campaign '{campaign.Name}' rolled back {(record.TriggerType == RollbackTrigger.Auto ? "automatically" : "manually")}",
            $"{record.DevicesRolledBack}/{record.DevicesTotal} device(s) restored in {seconds:F1} s (SLA {sla} s){(record.DevicesFailed > 0 ? $", {record.DevicesFailed} failed" : string.Empty)}. Reason: {record.TriggerReason}",
            "DeploymentCampaign", campaign.Id));
        logger.LogInformation("Campaign {CampaignId} rolled back in {Seconds:F1}s ({Status})", campaign.Id, seconds, record.Status);
        PublishCampaign(campaign, now);
        events.Publish(new CampaignEvent(campaign.Id, CampaignEventTypes.Rollback, now, new { record.Id, record.Status, record.DurationMs, record.DevicesRolledBack, record.DevicesFailed }));
    }

    private static bool IsAwaitingRollback(DeploymentTarget t, RollbackRecord record) =>
        t.Status is not (TargetStatus.Skipped or TargetStatus.RolledBack or TargetStatus.Pending)
        && !(t.Status == TargetStatus.Failed && t.FailedAt > record.StartedAt);

    // ------------------------------------------------------------------ transitions

    private void PromoteCore(DeploymentCampaign campaign, string reason, DateTimeOffset now)
    {
        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.InProgress);
        var from = campaign.Status;
        campaign.Status = CampaignStatus.InProgress;
        campaign.CanaryPassedAt = now;
        campaign.UpdatedAt = now;
        AddHistory(campaign, null, DeploymentEvents.CampaignPromoted, from, campaign.Status, new { Reason = reason, Full = campaign.Targets.Count(t => t.Wave == DeploymentWave.Full && t.Status == TargetStatus.Pending) }, now);
        _alerts.Add(new NotificationDraft("deployment.canary_passed", NotificationSeverity.Info, $"Campaign '{campaign.Name}': canary passed",
            reason + " Rolling out to the remaining devices.", "DeploymentCampaign", campaign.Id));
        PublishCampaign(campaign, now);
    }

    private async Task FailAsync(DeploymentCampaign campaign, string reason, DateTimeOffset now, CancellationToken ct)
    {
        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.Failed);
        var from = campaign.Status;
        campaign.Status = CampaignStatus.Failed;
        campaign.FailureReason = reason.Length > 1024 ? reason[..1024] : reason;
        campaign.UpdatedAt = now;
        AddHistory(campaign, null, DeploymentEvents.CampaignFailed, from, campaign.Status, new { Reason = reason, campaign.AutoRollback }, now);
        _alerts.Add(new NotificationDraft("deployment.failed", NotificationSeverity.Critical, $"Campaign '{campaign.Name}' failed", reason + (campaign.AutoRollback ? " Automatic rollback started." : " Automatic rollback is disabled."), "DeploymentCampaign", campaign.Id));
        PublishCampaign(campaign, now);
        if (campaign.AutoRollback)
        {
            StartRollback(campaign, RollbackTrigger.Auto, reason, detectedAt: now, now);
            await EvaluateRollbackAsync(campaign, now, ct); // completes immediately when nothing needs restoring
        }
    }

    private Guid StartRollback(DeploymentCampaign campaign, RollbackTrigger trigger, string reason, DateTimeOffset detectedAt, DateTimeOffset now)
    {
        CampaignStateMachine.EnsureTransition(campaign.Status, CampaignStatus.RollingBack);
        var from = campaign.Status;
        var toRestore = campaign.Targets.Where(t => TargetStateMachine.RequiresRollback(t.Status)).ToList();
        var previous = toRestore.Select(t => t.PreviousVersionId).Distinct().ToList();
        var record = new RollbackRecord
        {
            CampaignId = campaign.Id,
            TriggerType = trigger,
            TriggerReason = reason.Length > 1024 ? reason[..1024] : reason,
            FromVersionId = campaign.ModelVersionId,
            ToVersionId = previous.Count == 1 ? previous[0] : null,
            DetectedAt = detectedAt,
            StartedAt = now,
            DevicesTotal = toRestore.Count,
            Status = RollbackStatus.InProgress,
            InitiatedBy = trigger == RollbackTrigger.Manual ? actor.UserId : null,
        };
        campaign.Rollbacks.Add(record);

        foreach (var target in campaign.Targets.Where(t => t.Status == TargetStatus.Pending))
        {
            target.Status = TargetStatus.Skipped;
            target.LastError = "Campaign rolled back before the device was commanded.";
            target.UpdatedAt = now;
            AddHistory(campaign, target, DeploymentEvents.TargetSkipped, TargetStatus.Pending, TargetStatus.Skipped, new { Reason = target.LastError }, now);
        }

        foreach (var target in toRestore)
        {
            QueueRollback(campaign, target, reason, now);
            if (target.Device.Status is DeviceStatus.Online or DeviceStatus.Offline)
            {
                target.Device.Status = DeviceStatus.DeploymentInProgress;
                target.Device.UpdatedAt = now;
            }

            PublishTarget(campaign, target, now);
        }

        campaign.Status = CampaignStatus.RollingBack;
        campaign.UpdatedAt = now;
        AddHistory(campaign, null, DeploymentEvents.RollbackStarted, from, campaign.Status, new { RollbackId = record.Id, trigger, reason, Devices = toRestore.Count }, now);
        events.Publish(new CampaignEvent(campaign.Id, CampaignEventTypes.Rollback, now, new { record.Id, record.Status, record.TriggerType, record.DevicesTotal }));
        PublishCampaign(campaign, now);
        return record.Id;
    }

    /// <summary>An empty ToVersionId tells a device that had no model before the campaign to deactivate the faulty one.</summary>
    private void QueueRollback(DeploymentCampaign campaign, DeploymentTarget target, string reason, DateTimeOffset now)
    {
        var command = new DeviceCommand(CommandTypes.Rollback, Guid.CreateVersion7(), now, null, new RollbackCommand(campaign.Id, target.Id, target.PreviousVersionId ?? Guid.Empty, reason), null);
        _outbox.Add((target.DeviceId, command));
        target.UpdatedAt = now;
        AddHistory(campaign, target, DeploymentEvents.TargetRollbackSent, null, target.Status, new { command.CommandId, ToVersionId = target.PreviousVersionId }, now);
    }

    private static void ReleaseDevice(Device device, bool online, DateTimeOffset now)
    {
        if (device.Status == DeviceStatus.DeploymentInProgress)
        {
            device.Status = online ? DeviceStatus.Online : DeviceStatus.Offline;
            device.UpdatedAt = now;
        }
    }

    // ------------------------------------------------------------------ dispatch

    private async Task DispatchWaveAsync(DeploymentCampaign campaign, DeploymentWave wave, ModelPackage package, DateTimeOffset now, CancellationToken ct)
    {
        var limit = await config.GetIntAsync(SystemConfigKeys.CampaignMaxConcurrentNotifications, 50, ct);
        var inFlight = campaign.Targets.Count(t => t.Status is TargetStatus.Notified or TargetStatus.Downloading or TargetStatus.Verifying or TargetStatus.Installing);
        var budget = Math.Max(0, limit - inFlight);
        foreach (var target in campaign.Targets.Where(t => t.Wave == wave && t.Status == TargetStatus.Pending).Take(budget))
        {
            await SendDeployAsync(campaign, target, package, now, ct);
            AddHistory(campaign, target, DeploymentEvents.TargetNotified, TargetStatus.Pending, target.Status, null, now);
            PublishTarget(campaign, target, now);
        }
    }

    private async Task SendDeployAsync(DeploymentCampaign campaign, DeploymentTarget target, ModelPackage package, DateTimeOffset now, CancellationToken ct)
    {
        var ttl = TimeSpan.FromSeconds(Math.Max(300, await config.GetIntAsync(SystemConfigKeys.PackageDownloadUrlTtlSeconds, 300, ct)));
        var presigned = await storage.TryGetPresignedDownloadUrlAsync(package.PackageObjectKey, ttl, ct);
        var url = presigned?.ToString() ?? $"{ApiBaseUrl()}/api/agent/packages/{package.Id}/download/content";
        var command = new DeviceCommand(CommandTypes.Deploy, Guid.CreateVersion7(), now,
            new DeployCommand(campaign.Id, target.Id, package.Id, campaign.ModelVersionId, url, package.PackageSha256, package.SizeBytes, campaign.MaxP95LatencyMs), null, null);
        _outbox.Add((target.DeviceId, command));

        TargetStateMachine.EnsureTransition(target.Status, TargetStatus.Notified);
        target.Status = TargetStatus.Notified;
        target.NotifiedAt = now;
        target.UpdatedAt = now;
        var device = target.Device ?? await db.Devices.SingleAsync(d => d.Id == target.DeviceId, ct); // new targets have no navigation loaded yet
        if (device.Status is DeviceStatus.Online or DeviceStatus.Offline)
        {
            device.Status = DeviceStatus.DeploymentInProgress;
            device.UpdatedAt = now;
        }
    }

    /// <summary>Re-sends the deploy command to reachable devices that never acknowledged it (message lost, or the device reconnected later).</summary>
    private async Task ResendUnacknowledgedAsync(DeploymentCampaign campaign, ModelPackage package, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var target in campaign.Targets.Where(t => t.Status == TargetStatus.Notified && now - t.UpdatedAt >= ResendAfter && t.Device.LastSeenAt > t.NotifiedAt).ToList())
        {
            var notifiedAt = target.NotifiedAt;
            await SendDeployAsync(campaign, target, package, now, ct);
            target.NotifiedAt = notifiedAt; // the offline grace counts from the first notification
            logger.LogInformation("Re-sent deploy command for target {TargetId}", target.Id);
        }
    }

    private async Task ApplyOfflineGraceAsync(DeploymentCampaign campaign, DateTimeOffset now, CancellationToken ct)
    {
        var grace = TimeSpan.FromMinutes(campaign.OfflineGraceMinutes);
        var stale = campaign.Targets.Where(t => t.Status != TargetStatus.Pending && !TargetStateMachine.IsSettled(t.Status) && t.NotifiedAt is { } n && now - n > grace).ToList();
        if (stale.Count == 0)
        {
            return;
        }

        var ids = stale.Select(t => t.DeviceId).ToList();
        var lastSeen = await db.Devices.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.LastSeenAt }).ToDictionaryAsync(d => d.Id, d => d.LastSeenAt, ct);
        foreach (var target in stale)
        {
            var seen = lastSeen.GetValueOrDefault(target.DeviceId);
            if (target.Status != TargetStatus.Notified || seen >= target.NotifiedAt)
            {
                // Reachable but no result: a stuck installation is a failure, not an offline device.
                var stuckIn = target.Status;
                target.Status = TargetStatus.Failed;
                target.FailedAt = now;
                target.LastError = $"No result within {campaign.OfflineGraceMinutes} minute(s); last reported state {stuckIn}.";
                target.UpdatedAt = now;
                ReleaseDevice(target.Device, online: seen >= target.NotifiedAt, now);
                AddHistory(campaign, target, DeploymentEvents.TargetProgress, stuckIn, TargetStatus.Failed, new { Reason = target.LastError }, now);
                PublishTarget(campaign, target, now);
                continue;
            }

            target.Status = TargetStatus.Skipped;
            target.LastError = $"Device offline for more than {campaign.OfflineGraceMinutes} minute(s) after notification.";
            target.UpdatedAt = now;
            ReleaseDevice(target.Device, online: false, now);
            AddHistory(campaign, target, DeploymentEvents.TargetSkipped, TargetStatus.Notified, TargetStatus.Skipped, new { Reason = target.LastError }, now);
            PublishTarget(campaign, target, now);
        }
    }

    // ------------------------------------------------------------------ health

    private async Task<HealthSnapshotDto> HealthSnapshotAsync(DeploymentCampaign campaign, IReadOnlyList<DeploymentTarget> canary, DateTimeOffset now, CancellationToken ct)
    {
        var since = campaign.CanaryStartedAt ?? campaign.StartedAt ?? now;
        var deviceIds = canary.Select(t => t.DeviceId).ToList();
        var telemetry = await db.InferenceTelemetry.AsNoTracking()
            .Where(t => t.ModelVersionId == campaign.ModelVersionId && deviceIds.Contains(t.DeviceId) && t.ReceivedAt >= since) // server time: device clocks may be wrong
            .GroupBy(_ => 1)
            .Select(g => new { Inferences = g.Sum(t => t.InferenceCount), Failures = g.Sum(t => t.FailureCount), Anomalies = g.Sum(t => t.AnomalyCount), P95 = g.Max(t => t.LatencyP95Ms) })
            .SingleOrDefaultAsync(ct);
        var input = new CanaryHealthInput(
            canary.Count,
            canary.Count(t => t.Status == TargetStatus.Healthy),
            canary.Count(t => t.Status == TargetStatus.Failed),
            canary.Count(t => !TargetStateMachine.IsSettled(t.Status)),
            telemetry?.Inferences ?? 0,
            telemetry?.Failures ?? 0,
            telemetry?.P95 ?? 0f,
            ObservedFor(canary, now),
            telemetry?.Anomalies ?? 0);
        var maxAnomalyRate = await config.GetDecimalAsync(SystemConfigKeys.CampaignMaxAnomalyRate, 0.5m, ct);
        var evaluation = HealthPolicy.Evaluate(input, TimeSpan.FromSeconds(campaign.HealthWindowSeconds), campaign.MaxErrorRate, campaign.MaxP95LatencyMs, campaign.MinInferenceSamples, maxAnomalyRate);
        return new HealthSnapshotDto(evaluation.Verdict, evaluation.Reason, input.TargetsTotal, input.TargetsHealthy, input.TargetsFailed, input.TargetsPending,
            input.InferenceCount, input.FailureCount, evaluation.ErrorRate, input.P95LatencyMs, (int)input.Elapsed.TotalSeconds, now);
    }

    /// <summary>
    /// The health window starts when the last canary device is running the new version, so a slow download never eats
    /// the observation time. Stuck installs are failed by the grace period instead.
    /// </summary>
    private static TimeSpan ObservedFor(IReadOnlyList<DeploymentTarget> canary, DateTimeOffset now) =>
        canary.All(t => TargetStateMachine.IsSettled(t.Status)) && canary.Max(t => t.HealthyAt) is { } lastHealthy ? now - lastHealthy : TimeSpan.Zero;

    private async Task RecordHealthAsync(DeploymentCampaign campaign, HealthSnapshotDto snapshot, DateTimeOffset now, CancellationToken ct)
    {
        events.Publish(new CampaignEvent(campaign.Id, CampaignEventTypes.Health, now, snapshot));
        var last = await db.DeploymentHistory.AsNoTracking()
            .Where(h => h.CampaignId == campaign.Id && h.EventType == DeploymentEvents.HealthEvaluated)
            .OrderByDescending(h => h.OccurredAt).ThenByDescending(h => h.Id)
            .Select(h => new { h.ToStatus, h.Details })
            .FirstOrDefaultAsync(ct);
        var details = JsonDefaults.Serialize(snapshot);
        if (last is not null && last.ToStatus == snapshot.Verdict.ToString() && SameReason(last.Details, snapshot.Reason) && snapshot.Verdict == HealthVerdict.Undecided)
        {
            return; // unchanged verdict while the window is open: no new history row every tick
        }

        db.DeploymentHistory.Add(new DeploymentHistoryEntry
        {
            CampaignId = campaign.Id,
            EventType = DeploymentEvents.HealthEvaluated,
            FromStatus = null,
            ToStatus = snapshot.Verdict.ToString(),
            ActorType = ActorType.System,
            Details = details,
            OccurredAt = now,
        });
    }

    private static bool SameReason(string? details, string reason)
    {
        if (details is null)
        {
            return false;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(details);
            return doc.RootElement.TryGetProperty("reason", out var r) && r.GetString() == reason;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ helpers

    private async Task<DeploymentCampaign> LoadAsync(Guid id, CancellationToken ct) =>
        await db.DeploymentCampaigns
            .Include(c => c.ModelVersion).ThenInclude(v => v.Model)
            .Include(c => c.ModelVersion).ThenInclude(v => v.CompatibleClasses)
            .Include(c => c.Groups)
            .Include(c => c.Targets).ThenInclude(t => t.Device)
            .Include(c => c.Rollbacks)
            .SingleOrDefaultAsync(c => c.Id == id, ct)
        ?? throw new NotFoundException("DeploymentCampaign", id);

    private async Task<ModelPackage> CurrentPackageAsync(Guid versionId, CancellationToken ct) =>
        await db.ModelPackages.AsNoTracking().SingleOrDefaultAsync(p => p.ModelVersionId == versionId && p.IsCurrent, ct)
        ?? throw new BusinessRuleException("no_package", "The model version has no current package.");

    private async Task MarkFailedQuietlyAsync(Guid campaignId, string reason, CancellationToken ct)
    {
        try
        {
            var campaign = await LoadAsync(campaignId, ct);
            if (campaign.Status is CampaignStatus.Scheduled or CampaignStatus.InProgress)
            {
                var now = clock.GetUtcNow();
                var from = campaign.Status;
                campaign.Status = CampaignStatus.Failed;
                campaign.FailureReason = reason.Length > 1024 ? reason[..1024] : reason;
                campaign.UpdatedAt = now;
                AddHistory(campaign, null, DeploymentEvents.CampaignFailed, from, campaign.Status, new { Reason = reason }, now);
                await db.SaveChangesAsync(ct);
                PublishCampaign(campaign, now);
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or NotFoundException)
        {
            logger.LogError(ex, "Could not mark campaign {CampaignId} as failed", campaignId);
        }
    }

    private void AddHistory(DeploymentCampaign campaign, DeploymentTarget? target, string eventType, object? from, object? to, object? details, DateTimeOffset now) =>
        db.DeploymentHistory.Add(new DeploymentHistoryEntry
        {
            CampaignId = campaign.Id,
            Campaign = campaign,
            TargetId = target?.Id,
            Target = target,
            EventType = eventType,
            FromStatus = from?.ToString(),
            ToStatus = to?.ToString(),
            ActorType = actor.ActorType,
            ActorId = actor.UserId ?? actor.DeviceId,
            Details = details is null ? null : JsonDefaults.Serialize(details),
            OccurredAt = now,
        });

    private void PublishCampaign(DeploymentCampaign campaign, DateTimeOffset now) =>
        events.Publish(new CampaignEvent(campaign.Id, CampaignEventTypes.Campaign, now, new
        {
            campaign.Id,
            campaign.Status,
            campaign.FailureReason,
            campaign.StartedAt,
            campaign.CanaryStartedAt,
            campaign.CanaryPassedAt,
            campaign.CompletedAt,
            Targets = campaign.Targets.GroupBy(t => t.Status).ToDictionary(g => g.Key.ToString(), g => g.Count()),
        }));

    private void PublishTarget(DeploymentCampaign campaign, DeploymentTarget target, DateTimeOffset now) =>
        events.Publish(new CampaignEvent(campaign.Id, CampaignEventTypes.Target, now, new { target.Id, target.DeviceId, target.Wave, target.Status, target.LastError, target.AttemptCount }));

    private string ApiBaseUrl()
    {
        var configured = endpoints.Value.ApiBaseUrl;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.TrimEnd('/');
        }

        logger.LogWarning("Agent:ApiBaseUrl is not configured; deploy commands carry a localhost download URL");
        return "https://localhost:5001";
    }
}
