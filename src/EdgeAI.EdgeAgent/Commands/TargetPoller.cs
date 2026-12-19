using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Deployment;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.EdgeAgent.Commands;

/// <summary>
/// Desired state, pulled: at start and then every Agent:TargetPollSeconds the agent asks the platform which model it should run
/// (GET /api/agent/target) and installs it when the answer is a deploy command. Pushed commands (MQTT, HTTPS long poll) stay
/// the fast path; this loop is what lets a device that missed them catch up: one that was offline past its campaign's grace
/// period, or whose command was lost. A device without a model says so with the question: one that was set up again, or whose
/// storage was replaced, gets back the version its last rollout had installed.
/// </summary>
public sealed class TargetPoller(PlatformApiClient api, DeploymentExecutor executor, AgentState state, FaultInjection faults, IOptions<AgentOptions> options, ILogger<TargetPoller> logger)
{
    public async Task RunAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(10, options.Value.TargetPollSeconds));
        while (!ct.IsCancellationRequested)
        {
            if (!faults.Disconnected)
            {
                await CheckOnceAsync(ct);
            }

            await Task.Delay(interval, ct);
        }
    }

    /// <summary>Asks for the target once and deploys it. Returns true when a deployment ran.</summary>
    public async Task<bool> CheckOnceAsync(CancellationToken ct)
    {
        if (executor.IsBusy)
        {
            return false; // a pushed command is being executed; ask again next time
        }

        DeviceCommand? command;
        try
        {
            command = await api.GetTargetAsync(runsNoModel: state.CurrentVersionId is null, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug("Target not available ({Error}); asking again later", ex.Message);
            return false;
        }

        if (command is not { Type: CommandTypes.Deploy, Deploy: { } deploy } || executor.IsBusy)
        {
            return false;
        }

        logger.LogInformation("The platform expects model version {VersionId} (campaign {CampaignId}); this device runs {Current}. Deploying it.",
            deploy.VersionId, deploy.CampaignId, state.CurrentVersionId?.ToString() ?? "no model");
        await executor.DeployAsync(deploy, ct);
        return true;
    }
}
