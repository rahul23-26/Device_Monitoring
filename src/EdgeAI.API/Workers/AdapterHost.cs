using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Registry;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Integration;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.API.Workers;

/// <summary>Adapter secrets from the host's configuration: AdapterSecrets__NAME in the environment, or the same section in Vault.</summary>
public sealed class ConfigurationAdapterSecrets(IConfiguration configuration) : IAdapterSecrets
{
    public IReadOnlyDictionary<string, string> Values =>
        configuration.GetSection("AdapterSecrets").GetChildren().Where(c => !string.IsNullOrEmpty(c.Value)).ToDictionary(c => c.Key, c => c.Value!, StringComparer.Ordinal);
}

/// <summary>
/// Runs the adapter of every device whose configuration is enabled, on the platform itself: one <see cref="AdapterRunner"/> per device.
/// Readings, errors and the state of each connection go to the database through <see cref="IAdapterIngest"/>.
/// The platform is then the reader of the device, not its gateway: the readings carry no gateway id.
/// </summary>
public sealed class AdapterHost(IServiceScopeFactory scopes, AdapterCatalogue catalogue, IAdapterSecrets secrets, TimeProvider clock, ILogger<AdapterHost> logger) : IAsyncDisposable
{
    private sealed record Running(Guid DeviceId, string AdapterKey, DateTimeOffset ConfiguredAt, AdapterRunner Runner, CancellationTokenSource Stop, Task Task)
    {
        public AdapterHealth? Reported { get; set; }
    }

    private readonly Dictionary<Guid, Running> _running = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public int RunningCount => _running.Count(r => !r.Value.Task.IsCompleted);

    /// <summary>Starts, restarts and stops runners so that they match the stored configurations, then records the state of each connection.</summary>
    public async Task<string?> ReconcileAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IEdgeAiDbContext>();
            var wanted = await db.DeviceAdapterConfigurations.IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.Enabled && c.Device.IntegrationMode != DeviceIntegrationMode.NativeEdgeAgent)
                .Select(c => new
                {
                    c.DeviceId, c.AdapterKey, c.Settings, c.PollIntervalSeconds, c.UpdatedAt,
                    Category = c.Device.DeviceType == null ? null : c.Device.DeviceType.Category.Name,
                    Type = c.Device.DeviceType == null ? null : c.Device.DeviceType.Name,
                    Projects = db.ProjectDevices.Where(m => m.DeviceId == c.DeviceId).Select(m => m.ProjectId).Take(2).ToList(),
                })
                .ToListAsync(ct);
            var ingest = scope.ServiceProvider.GetRequiredService<IAdapterIngest>();
            var started = 0;
            var stopped = 0;

            foreach (var running in _running.Values.ToList())
            {
                var still = wanted.FirstOrDefault(w => w.DeviceId == running.DeviceId);
                if (still is null || still.UpdatedAt != running.ConfiguredAt || still.AdapterKey != running.AdapterKey)
                {
                    await StopAsync(running);
                    _running.Remove(running.DeviceId);
                    stopped++;
                    if (still is null)
                    {
                        await ingest.UpdateConnectionAsync(running.DeviceId, running.AdapterKey, null, running.Runner.Health with { State = ConnectionState.Disconnected, ConsecutiveFailures = 0 }, ct);
                    }
                }
            }

            foreach (var configuration in wanted.Where(w => !_running.ContainsKey(w.DeviceId)))
            {
                if (catalogue.Find(configuration.AdapterKey) is not { } adapter)
                {
                    continue; // shown on the device as a problem of its configuration
                }

                // A device in exactly one project marks its readings with it; with several, the project is found through the membership.
                var context = new SourceContext(configuration.Projects.Count == 1 ? configuration.Projects[0] : null, configuration.DeviceId, null, configuration.Category, configuration.Type);
                var sink = new Sink(scopes, adapter.Descriptor.Key, logger);
                var options = new RunnerOptions { PollInterval = TimeSpan.FromSeconds(configuration.PollIntervalSeconds) };
                var runner = new AdapterRunner(adapter, AdapterConfiguration.Parse(configuration.Settings, secrets.Values), context, sink, sink, options, clock);
                var stop = new CancellationTokenSource();
                var task = Task.Run(() => runner.RunAsync(stop.Token), CancellationToken.None);
                _running[configuration.DeviceId] = new Running(configuration.DeviceId, adapter.Descriptor.Key, configuration.UpdatedAt, runner, stop, task);
                started++;
            }

            foreach (var running in _running.Values)
            {
                var health = running.Runner.Health;
                if (running.Task.IsFaulted)
                {
                    logger.LogError(running.Task.Exception, "The adapter runner of device {DeviceId} ended with an error", running.DeviceId);
                    health = health with { State = ConnectionState.Faulted };
                }

                if (running.Reported != health)
                {
                    await ingest.UpdateConnectionAsync(running.DeviceId, running.AdapterKey, null, health, ct);
                    running.Reported = health;
                }
            }

            return started + stopped > 0 ? $"{started} started, {stopped} stopped, {RunningCount} running" : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var running in _running.Values.ToList())
        {
            await StopAsync(running);
        }

        _running.Clear();
        _gate.Dispose();
    }

    private static async Task StopAsync(Running running)
    {
        await running.Stop.CancelAsync();
        try
        {
            await running.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            // the runner ends with its token
        }
        catch (Exception)
        {
            // an error of the runner itself was logged when its state was recorded
        }

        running.Stop.Dispose();
    }

    /// <summary>Stores through a scope of its own for each call: a runner lives for days, a database context must not.</summary>
    private sealed class Sink(IServiceScopeFactory scopes, string adapterKey, ILogger logger) : ITelemetrySink, IErrorSink
    {
        public async Task<string?> KeepPayloadAsync(SourceContext context, ReadOnlyMemory<byte> payload, string? format, CancellationToken ct)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<IAdapterIngest>().KeepPayloadAsync(context, payload, format, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The original payload of device {DeviceId} could not be kept", context.DeviceId);
                return null;
            }
        }

        public async Task PublishAsync(IReadOnlyList<TelemetryEnvelope> envelopes, CancellationToken ct)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAdapterIngest>().StoreReadingsAsync(envelopes, ct);
        }

        public async Task ReportAsync(NormalizedError error, CancellationToken ct)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IAdapterIngest>().StoreErrorAsync(error, adapterKey, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The error {Code} of device {DeviceId} could not be stored", error.ErrorCode, error.DeviceId);
            }
        }
    }
}

/// <summary>Keeps <see cref="AdapterHost"/> in step with the stored configurations.</summary>
public sealed class AdapterHostWorker(AdapterHost host, IConfiguration configuration, JobMonitor jobs, ILogger<AdapterHostWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workers:Enabled", true) || !configuration.GetValue("Integration:HostAdapters", true))
        {
            return;
        }

        jobs.Register("adapters", "Reads devices that are connected through an adapter", Interval);
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await jobs.RunAsync("adapters", () => host.ReconcileAsync(stoppingToken));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Adapter reconciliation failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }
}
