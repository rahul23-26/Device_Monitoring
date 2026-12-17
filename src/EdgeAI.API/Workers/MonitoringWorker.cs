using EdgeAI.Application.SystemConfig;
using EdgeAI.Application.Telemetry;
using EdgeAI.Shared.Constants;

namespace EdgeAI.API.Workers;

/// <summary>Runs device health grading, drift analysis and telemetry retention, each on its own interval.</summary>
public sealed class MonitoringWorker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, JobMonitor jobs, ILogger<MonitoringWorker> logger) : BackgroundService
{
    private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RetentionInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:Enabled", true))
        {
            return;
        }

        jobs.Register("device-health", "Grades the health of every device", HealthInterval);
        jobs.Register("drift", "Compares sensor data with the training data", TimeSpan.FromSeconds(60));
        jobs.Register("retention", "Deletes telemetry past its retention period", RetentionInterval);
        var nextDrift = clock.GetUtcNow();
        var nextRetention = nextDrift;
        using var timer = new PeriodicTimer(HealthInterval, clock);
        try
        {
            do
            {
                await RunAsync("device-health", s => s.EvaluateDeviceHealthAsync(stoppingToken), stoppingToken);
                if (clock.GetUtcNow() >= nextDrift)
                {
                    await RunAsync("drift", s => s.EvaluateDriftAsync(stoppingToken), stoppingToken);
                    nextDrift = clock.GetUtcNow().AddSeconds(await DriftIntervalAsync(stoppingToken));
                }

                if (clock.GetUtcNow() >= nextRetention)
                {
                    await RunAsync("retention", s => s.ApplyRetentionAsync(stoppingToken), stoppingToken);
                    nextRetention = clock.GetUtcNow() + RetentionInterval;
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>A failing task is logged and tried again next time; it never stops the others.</summary>
    private async Task RunAsync(string name, Func<IMonitoringService, Task<int>> work, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await jobs.RunAsync(name, async () => await work(scope.ServiceProvider.GetRequiredService<IMonitoringService>()) is var count and > 0 ? $"{count} change(s)" : null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "{Task} failed", name);
        }
    }

    private async Task<int> DriftIntervalAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            return Math.Clamp(await scope.ServiceProvider.GetRequiredService<ISystemConfigReader>().GetIntAsync(SystemConfigKeys.DriftEvaluationIntervalSeconds, 60, ct), 10, 86_400);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Drift interval could not be read; using 60 s");
            return 60;
        }
    }
}
