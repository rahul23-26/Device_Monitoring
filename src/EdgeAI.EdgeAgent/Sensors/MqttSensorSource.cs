using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;

namespace EdgeAI.EdgeAgent.Sensors;

/// <summary>Subscribes to sensors/{deviceId}/stream (published by the synthetic-data-generator or a real gateway bridge).</summary>
public sealed class MqttSensorSource(string host, int port, Guid deviceId, ILogger logger) : ISensorSource
{
    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private readonly Channel<SensorSample> _channel = Channel.CreateBounded<SensorSample>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public string Name => "mqtt";

    public static string Topic(Guid deviceId) => $"sensors/{deviceId}/stream";

    public async IAsyncEnumerable<SensorSample> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        _client.ApplicationMessageReceivedAsync += e =>
        {
            try
            {
                var sample = JsonSerializer.Deserialize(e.ApplicationMessage.Payload.ToArray(), AgentJsonContext.Default.SensorSample);
                if (sample is not null)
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

        await _client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(host, port).WithClientId($"sensor-{deviceId}").Build(), ct);
        await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(Topic(deviceId), MqttQualityOfServiceLevel.AtMostOnce).Build(), ct);
        logger.LogInformation("Sensor stream subscribed: {Topic}", Topic(deviceId));

        await foreach (var sample in _channel.Reader.ReadAllAsync(ct))
        {
            yield return sample;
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
