using EdgeAI.Application.Connectors;
using EdgeAI.Application.Reviews;
using EdgeAI.Application.SystemConfig;

namespace EdgeAI.API.Workers;

/// <summary>Sends due webhooks and puts new anomaly windows up for review.</summary>
public sealed class PlatformWorker(IServiceScopeFactory scopes, IConfiguration configuration, JobMonitor jobs, ILogger<PlatformWorker> logger) : BackgroundService
{
    private const string Webhooks = "webhooks";
    private const string Reviews = "anomaly-reviews";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    private const int ReviewEvery = 6;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:Enabled", true))
        {
            return;
        }

        jobs.Register(Webhooks, "Sends notifications to connected systems", Interval);
        jobs.Register(Reviews, "Puts anomalies up for review", Interval * ReviewEvery);
        using var timer = new PeriodicTimer(Interval);
        try
        {
            for (var tick = 0; await timer.WaitForNextTickAsync(stoppingToken); tick++)
            {
                await RunAsync(Webhooks, async sp =>
                {
                    var (delivered, failed) = await sp.GetRequiredService<IWebhookService>().DeliverDueAsync(stoppingToken);
                    return delivered + failed == 0 ? null : $"{delivered} sent, {failed} not delivered";
                }, stoppingToken);
                if (tick % ReviewEvery == 0)
                {
                    await RunAsync(Reviews, async sp => await sp.GetRequiredService<IAnomalyReviewService>().CollectAsync(stoppingToken) is var added and > 0 ? $"{added} added" : null, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private async Task RunAsync(string job, Func<IServiceProvider, Task<string?>> work, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await jobs.RunAsync(job, () => work(scope.ServiceProvider));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Job {Job} failed", job);
        }
    }
}
