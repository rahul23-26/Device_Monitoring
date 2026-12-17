using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;

namespace EdgeAI.Domain.StateMachines;

/// <summary>Legal transitions for a <see cref="TargetStatus"/> (one device inside one campaign).</summary>
public static class TargetStateMachine
{
    private static readonly IReadOnlyDictionary<TargetStatus, TargetStatus[]> Transitions = new Dictionary<TargetStatus, TargetStatus[]>
    {
        [TargetStatus.Pending] = [TargetStatus.Notified, TargetStatus.Skipped, TargetStatus.Failed],
        [TargetStatus.Notified] = [TargetStatus.Downloading, TargetStatus.Verifying, TargetStatus.Installing, TargetStatus.Installed, TargetStatus.Healthy, TargetStatus.Failed, TargetStatus.RolledBack, TargetStatus.Skipped],
        [TargetStatus.Downloading] = [TargetStatus.Verifying, TargetStatus.Failed, TargetStatus.RolledBack],
        [TargetStatus.Verifying] = [TargetStatus.Installing, TargetStatus.Failed, TargetStatus.RolledBack],
        [TargetStatus.Installing] = [TargetStatus.Installed, TargetStatus.Healthy, TargetStatus.Failed, TargetStatus.RolledBack],
        [TargetStatus.Installed] = [TargetStatus.Healthy, TargetStatus.Failed, TargetStatus.RolledBack],
        [TargetStatus.Healthy] = [TargetStatus.Failed, TargetStatus.RolledBack],
        [TargetStatus.Failed] = [TargetStatus.Notified, TargetStatus.RolledBack],
        [TargetStatus.RolledBack] = [TargetStatus.Failed],
        [TargetStatus.Skipped] = [TargetStatus.Notified],
    };

    public static bool CanTransition(TargetStatus from, TargetStatus to) =>
        from == to || (Transitions.TryGetValue(from, out var allowed) && allowed.Contains(to));

    public static void EnsureTransition(TargetStatus from, TargetStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidStateTransitionException("DeploymentTarget", from.ToString(), to.ToString());
        }
    }

    /// <summary>A target that received the new package and must be restored on rollback.</summary>
    public static bool RequiresRollback(TargetStatus status) =>
        status is TargetStatus.Notified or TargetStatus.Downloading or TargetStatus.Verifying
            or TargetStatus.Installing or TargetStatus.Installed or TargetStatus.Healthy or TargetStatus.Failed;

    public static bool IsSettled(TargetStatus status) =>
        status is TargetStatus.Healthy or TargetStatus.Failed or TargetStatus.RolledBack or TargetStatus.Skipped;
}
