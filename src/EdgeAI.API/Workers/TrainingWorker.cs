using EdgeAI.Application.SystemConfig;
using EdgeAI.Application.Training;

namespace EdgeAI.API.Workers;

/// <summary>
/// Automatic training on the platform: registers and rolls out the models devices trained (every 30 seconds), follows their rollouts,
/// trains shared models when their devices sent enough new readings (every 30 minutes) and deletes old training readings (daily).
/// </summary>
public sealed class TrainingWorker(IServiceScopeFactory scopes, IConfiguration configuration, JobMonitor jobs, ILogger<TrainingWorker> logger) : BackgroundService
{
    private const string Register = "training-register";
    private const string Shared = "training-shared";
    private const string Prune = "training-prune";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private const int SharedEvery = 60;
    private const int PruneEvery = 2880;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:Enabled", true))
        {
            return;
        }

        jobs.Register(Register, "Registers, tests and rolls out the models devices trained on their own readings", Interval);
        jobs.Register(Shared, "Trains models shared by devices of one kind with the same readings", Interval * SharedEvery);
        jobs.Register(Prune, "Deletes training readings past their retention", Interval * PruneEvery);
        using var timer = new PeriodicTimer(Interval);
        try
        {
            // The first shared pass waits a few minutes after start: devices reconnect and send their readings first.
            for (var tick = 1; await timer.WaitForNextTickAsync(stoppingToken); tick++)
            {
                await RunAsync(Register, async sp =>
                {
                    var training = sp.GetRequiredService<IAutomaticTrainingService>();
                    var registered = await training.RegisterReceivedAsync(stoppingToken);
                    var tracked = await training.TrackRolloutsAsync(stoppingToken);
                    return registered + tracked == 0 ? null : $"{registered} models handled, {tracked} rollouts finished";
                }, stoppingToken);
                if (tick % SharedEvery == 10)
                {
                    await RunAsync(Shared, async sp =>
                    {
                        var result = await sp.GetRequiredService<IAutomaticTrainingService>().TrainSharedAsync(null, force: false, stoppingToken);
                        return result.Trained == 0 ? null : $"{result.Trained} shared models trained";
                    }, stoppingToken);
                }

                if (tick % PruneEvery == 20)
                {
                    await RunAsync(Prune, async sp => await sp.GetRequiredService<IAutomaticTrainingService>().PruneAsync(stoppingToken) is var removed and > 0 ? $"{removed} readings deleted" : null, stoppingToken);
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
