using EdgeAI.Application.Devices;

namespace EdgeAI.API.Workers;

/// <summary>
/// Marks devices Offline when no heartbeat, MQTT presence or telemetry arrived within presence.offline_after_seconds.
/// MQTT last-will messages flip devices Offline immediately once the broker bridge is wired; this sweep is the
/// safety net for lost wills and HTTP-only agents.
/// </summary>
public sealed class PresenceMonitor(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<PresenceMonitor> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:Enabled", true))
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<IPresenceService>().SweepOfflineAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Presence sweep failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }
}
