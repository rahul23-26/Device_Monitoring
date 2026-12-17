using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Agent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Deployments;

/// <summary>
/// Applies a device's <see cref="DeploymentProgress"/> report to its deployment target. Phase 6 records the target
/// state and history; the Phase 7 orchestrator builds campaign-level evaluation (canary promotion, rollback) on top.
/// </summary>
public interface IDeploymentProgressHandler
{
    Task HandleAsync(Guid deviceId, DeploymentProgress progress, CancellationToken ct);
}

public sealed class DeploymentProgressService(IEdgeAiDbContext db, IRolloutOrchestrator orchestrator, ICurrentActor actor, TimeProvider clock, ILogger<DeploymentProgressService> logger) : IDeploymentProgressHandler
{
    /// <summary>Monotonic ranks: a late or duplicated report never moves a target backwards.</summary>
    private static readonly IReadOnlyDictionary<TargetStatus, int> Rank = new Dictionary<TargetStatus, int>
    {
        [TargetStatus.Pending] = 0,
        [TargetStatus.Notified] = 1,
        [TargetStatus.Downloading] = 2,
        [TargetStatus.Verifying] = 3,
        [TargetStatus.Installing] = 4,
        [TargetStatus.Installed] = 5,
        [TargetStatus.Healthy] = 6,
        [TargetStatus.Failed] = 7,
        [TargetStatus.RolledBack] = 8,
        [TargetStatus.Skipped] = 8,
    };

    public static TargetStatus? MapStatus(string status) => status switch
    {
        ProgressStatus.Downloading => TargetStatus.Downloading,
        ProgressStatus.Verifying => TargetStatus.Verifying,
        ProgressStatus.Installing => TargetStatus.Installing,
        ProgressStatus.Installed => TargetStatus.Installed,
        ProgressStatus.Healthy => TargetStatus.Healthy,
        ProgressStatus.Failed => TargetStatus.Failed,
        ProgressStatus.RolledBack => TargetStatus.RolledBack,
        _ => null,
    };

    public async Task HandleAsync(Guid deviceId, DeploymentProgress progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var target = await db.DeploymentTargets.Include(t => t.Campaign).Include(t => t.Device)
            .SingleOrDefaultAsync(t => t.CampaignId == progress.CampaignId && t.DeviceId == deviceId, ct)
            ?? throw new NotFoundException($"Device '{deviceId}' has no target in campaign '{progress.CampaignId}'.");
        if (progress.TargetId != Guid.Empty && progress.TargetId != target.Id)
        {
            throw new ForbiddenException("The reported target does not belong to this device.");
        }

        var next = MapStatus(progress.Status) ?? throw new Domain.Exceptions.BusinessRuleException("invalid_status", $"Unknown progress status '{progress.Status}'.");
        var from = target.Status;
        var now = clock.GetUtcNow();

        // Failed may follow any non-terminal state; RolledBack may follow Failed. Everything else must move forward.
        var allowed = next switch
        {
            TargetStatus.Failed => from is not (TargetStatus.RolledBack or TargetStatus.Skipped),
            TargetStatus.RolledBack => from is not TargetStatus.Skipped,
            _ => Rank[next] > Rank[from],
        };
        if (!allowed)
        {
            logger.LogDebug("Ignoring out-of-order progress {Status} for target {TargetId} currently {Current}", next, target.Id, from);
            return;
        }

        // Server time only: device clocks drift, and the rollback SLA and ordering depend on these timestamps. The device time stays in the history details.
        target.Status = next;
        target.UpdatedAt = now;
        switch (next)
        {
            case TargetStatus.Downloading:
                target.AttemptCount++;
                break;
            case TargetStatus.Installed:
                target.InstalledAt = now;
                target.HealthCheckLatencyMs = progress.HealthCheckLatencyMs ?? target.HealthCheckLatencyMs;
                break;
            case TargetStatus.Healthy:
                target.HealthyAt = now;
                target.InstalledAt ??= now;
                target.HealthCheckLatencyMs = progress.HealthCheckLatencyMs ?? target.HealthCheckLatencyMs;
                target.Device.CurrentModelVersionId = progress.ActiveVersionId ?? target.Campaign.ModelVersionId;
                break;
            case TargetStatus.Failed:
                target.FailedAt = now;
                target.LastError = Truncate($"{progress.ErrorCode}: {progress.Message}", 1024);
                break;
            case TargetStatus.RolledBack:
                target.RolledBackAt = now;
                target.LastError ??= progress.Message is null ? null : Truncate(progress.Message, 1024);
                target.Device.CurrentModelVersionId = progress.ActiveVersionId ?? target.PreviousVersionId;
                break;
        }

        if (TargetStateMachine.IsSettled(next) && target.Device.Status == DeviceStatus.DeploymentInProgress)
        {
            target.Device.Status = DeviceStatus.Online;
        }

        target.Device.UpdatedAt = now;
        db.DeploymentHistory.Add(new DeploymentHistoryEntry
        {
            CampaignId = target.CampaignId,
            TargetId = target.Id,
            EventType = "target.progress",
            FromStatus = from.ToString(),
            ToStatus = next.ToString(),
            ActorType = ActorType.Device,
            ActorId = actor.DeviceId ?? deviceId,
            Details = JsonDefaults.Serialize(new { progress.ErrorCode, progress.Message, progress.HealthCheckLatencyMs, progress.ActiveVersionId, ReportedAt = progress.At }),
            OccurredAt = now,
        });
        await db.SaveChangesAsync(ct);
        await orchestrator.EvaluateAsync(target.CampaignId, ct);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
