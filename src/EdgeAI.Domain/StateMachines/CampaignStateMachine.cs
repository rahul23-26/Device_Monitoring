using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;

namespace EdgeAI.Domain.StateMachines;

/// <summary>
/// Legal transitions for <see cref="CampaignStatus"/>. Mirrors documentation/architecture/02-solution-architecture.md section 8.
/// </summary>
public static class CampaignStateMachine
{
    private static readonly IReadOnlyDictionary<CampaignStatus, CampaignStatus[]> Transitions = new Dictionary<CampaignStatus, CampaignStatus[]>
    {
        [CampaignStatus.Draft] = [CampaignStatus.Scheduled, CampaignStatus.InProgress, CampaignStatus.Cancelled],
        [CampaignStatus.Scheduled] = [CampaignStatus.InProgress, CampaignStatus.Draft, CampaignStatus.Cancelled],
        [CampaignStatus.InProgress] = [CampaignStatus.Canary, CampaignStatus.Successful, CampaignStatus.Failed, CampaignStatus.Paused, CampaignStatus.RollingBack],
        [CampaignStatus.Canary] = [CampaignStatus.InProgress, CampaignStatus.Failed, CampaignStatus.Paused, CampaignStatus.RollingBack],
        [CampaignStatus.Paused] = [CampaignStatus.InProgress, CampaignStatus.Canary, CampaignStatus.RollingBack, CampaignStatus.Failed],
        [CampaignStatus.Failed] = [CampaignStatus.RollingBack],
        [CampaignStatus.Successful] = [CampaignStatus.RollingBack],
        [CampaignStatus.RollingBack] = [CampaignStatus.RolledBack, CampaignStatus.Failed],
        [CampaignStatus.RolledBack] = [],
        [CampaignStatus.Cancelled] = [],
    };

    public static bool CanTransition(CampaignStatus from, CampaignStatus to) =>
        Transitions.TryGetValue(from, out var allowed) && allowed.Contains(to);

    public static void EnsureTransition(CampaignStatus from, CampaignStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidStateTransitionException(nameof(DeploymentCampaignStatusName), from.ToString(), to.ToString());
        }
    }

    public static bool IsTerminal(CampaignStatus status) =>
        status is CampaignStatus.RolledBack or CampaignStatus.Cancelled;

    /// <summary>Campaigns in these states are actively commanding devices.</summary>
    public static bool IsActive(CampaignStatus status) =>
        status is CampaignStatus.InProgress or CampaignStatus.Canary or CampaignStatus.RollingBack;

    public static bool IsEditable(CampaignStatus status) =>
        status is CampaignStatus.Draft or CampaignStatus.Scheduled;

    private const string DeploymentCampaignStatusName = "DeploymentCampaign";
}
