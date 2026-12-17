using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using Microsoft.Extensions.Logging;

namespace EdgeAI.EdgeAgent.Commands;

/// <summary>
/// Receives commands over HTTPS while there is no broker session: sites that block MQTT, installations without a
/// broker, or a broker outage. The server holds each request until a command arrives, so delivery is immediate.
/// </summary>
public sealed class HttpCommandPoller(PlatformApiClient api, ICommandChannel broker, CommandDispatcher dispatcher, FaultInjection faults, ILogger<HttpCommandPoller> logger)
{
    public const int WaitSeconds = 20;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(2);

    public async Task RunAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            if (broker.IsConnected || faults.Disconnected)
            {
                await Task.Delay(Idle, ct);
                continue;
            }

            try
            {
                foreach (var command in await api.ReceiveCommandsAsync(WaitSeconds, ct))
                {
                    await dispatcher.HandleAsync(command, ct);
                }

                failures = 0;
            }
            catch (Exception ex) when (ex is HttpRequestException or PlatformApiException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                failures++;
                var delay = TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(failures, 5))));
                logger.LogWarning("Commands could not be received ({Error}); retrying in {Delay}", ex.Message, delay);
                await Task.Delay(delay, ct);
            }
        }
    }
}
