using EdgeAI.Application.Deployments;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Shared.Constants;

namespace EdgeAI.API.Workers;

/// <summary>
/// Time-based half of the rollout: starts due scheduled campaigns and re-evaluates active ones every
/// campaign.health_evaluation_interval_seconds. Progress reports trigger the reactive half directly.
/// </summary>
public sealed class RolloutWorker(IServiceScopeFactory scopes, IConfiguration configuration, JobMonitor jobs, ILogger<RolloutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:Enabled", true))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var interval = 10;
            try
            {
                using var scope = scopes.CreateScope();
                interval = await scope.ServiceProvider.GetRequiredService<ISystemConfigReader>().GetIntAsync(SystemConfigKeys.CampaignHealthEvaluationIntervalSeconds, 10, stoppingToken);
                jobs.Register("rollouts", "Starts scheduled rollouts and checks running ones", TimeSpan.FromSeconds(interval));
                await jobs.RunAsync("rollouts", async () => await scope.ServiceProvider.GetRequiredService<IRolloutOrchestrator>().TickAsync(stoppingToken) is var count and > 0 ? $"{count} rollout(s) checked" : null);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Rollout tick failed");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(interval, 1, 300)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
