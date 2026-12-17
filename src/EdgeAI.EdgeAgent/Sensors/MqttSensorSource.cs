using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;

namespace EdgeAI.EdgeAgent.Sensors;

/// <summary>
/// Subscribes to sensors/{deviceId}/stream on the broker the sensors publish to, normally one on the gateway itself
/// (Agent:SensorMqttHost). A lost connection is opened again; meanwhile there are no samples.
/// </summary>
public sealed class MqttSensorSource(string host, int port, Guid deviceId, ILogger logger) : ISensorSource
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private readonly Channel<SensorSample> _channel = Channel.CreateBounded<SensorSample>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public string Name => SensorSources.Mqtt;

    public static string Topic(Guid deviceId) => $"sensors/{deviceId}/stream";

    public async IAsyncEnumerable<SensorSample> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        _client.ApplicationMessageReceivedAsync += e =>
        {
            try
            {
                var sample = JsonSerializer.Deserialize(e.ApplicationMessage.Payload.ToArray(), AgentJsonContext.Default.SensorSample);
                if (sample is { Features.Count: > 0 })
                {
                    _channel.Writer.TryWrite(sample);
                }
            }
            catch (JsonException ex)
            {
                logger.LogDebug("Bad sensor payload: {Error}", ex.Message);
            }

            return Task.CompletedTask;
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var connection = KeepConnectedAsync(stop.Token);
        try
        {
            await foreach (var sample in _channel.Reader.ReadAllAsync(ct))
            {
                yield return sample;
            }
        }
        finally
        {
            await stop.CancelAsync();
            await connection;
        }
    }

    private async Task KeepConnectedAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                if (!_client.IsConnected)
                {
                    try
                    {
                        await _client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(host, port).WithClientId($"sensor-{deviceId}").Build(), ct);
                        await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(Topic(deviceId), MqttQualityOfServiceLevel.AtMostOnce).Build(), ct);
                        logger.LogInformation("Sensor stream subscribed: {Topic} on {Host}:{Port}", Topic(deviceId), host, port);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        logger.LogWarning("Sensor broker {Host}:{Port} is not available ({Error}); retrying", host, port, ex.Message);
                    }
                }

                await Task.Delay(RetryDelay, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // closing
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client.IsConnected)
        {
            await _client.DisconnectAsync();
        }

        _client.Dispose();
    }
}
