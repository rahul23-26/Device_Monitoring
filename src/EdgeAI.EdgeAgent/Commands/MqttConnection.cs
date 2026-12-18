using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace EdgeAI.EdgeAgent.Commands;

/// <summary>
/// MQTT session with the platform broker (mTLS): receives commands, publishes retained presence with a Last-Will so the
/// server marks the device Offline the moment the session drops, and publishes heartbeats, telemetry, inference windows
/// and deployment status. An upload counts as delivered only when the platform confirms it on the sync topic, not when
/// the broker accepts it. Reconnects with backoff; the "disconnected" fault switch tears the session down on purpose.
/// </summary>
public sealed class MqttConnection(IOptions<AgentOptions> options, CertificateStore store, AgentState state, FaultInjection faults, ILogger<MqttConnection> logger) : ICommandChannel, IDisposable
{
    private readonly AgentOptions _options = options.Value;
    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private readonly TimeSpan _answerTimeout = TimeSpan.FromSeconds(Math.Max(1, options.Value.MqttAnswerTimeoutSeconds));
    private static readonly TimeSpan PauseAfterTimeout = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<TelemetrySync>> _waiting = new();
    private DateTimeOffset _telemetryPausedUntil;

    public bool IsConnected => _client.IsConnected;

    /// <param name="onCommand">Receives raw command payloads. Passed in by the worker: the dispatcher reports progress through this connection, so it cannot be a constructor dependency.</param>
    public async Task RunAsync(Func<byte[], CancellationToken, Task> onCommand, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onCommand);
        if (string.IsNullOrWhiteSpace(_options.MqttHost))
        {
            logger.LogInformation("Agent:MqttHost is empty; commands are received over HTTPS");
            return;
        }

        var commands = EdgeTopics.DeploymentCommand(_options.DeviceCode);
        var sync = EdgeTopics.Sync(_options.DeviceCode);
        // A deployment takes minutes. It runs on a queue of its own: answers to uploads arrive through the same session and must not wait for it.
        var queue = Channel.CreateUnbounded<byte[]>();
        var worker = ExecuteCommandsAsync(queue.Reader, onCommand, ct);
        _client.ApplicationMessageReceivedAsync += e =>
        {
            if (e.ApplicationMessage.Topic == commands)
            {
                queue.Writer.TryWrite(e.ApplicationMessage.Payload.ToArray());
            }
            else if (e.ApplicationMessage.Topic == sync)
            {
                Answer(e.ApplicationMessage.Payload.ToArray());
            }

            return Task.CompletedTask;
        };

        var attempt = 0;
        var presenceDue = DateTimeOffset.MinValue;
        Guid? announcedVersion = null;
        while (!ct.IsCancellationRequested)
        {
            if (faults.Disconnected)
            {
                if (_client.IsConnected)
                {
                    logger.LogWarning("Simulated disconnect: dropping MQTT session (Last-Will will mark the device offline)");
                    await _client.DisconnectAsync(new MqttClientDisconnectOptions { Reason = MqttClientDisconnectOptionsReason.DisconnectWithWillMessage }, ct);
                }

                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                continue;
            }

            if (!_client.IsConnected)
            {
                try
                {
                    await _client.ConnectAsync(BuildOptions(), ct);
                    await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(commands, MqttQualityOfServiceLevel.AtLeastOnce).WithTopicFilter(sync, MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
                    presenceDue = DateTimeOffset.MinValue;
                    attempt = 0;
                    logger.LogInformation("MQTT connected to {Host}:{Port}, subscribed to {Topic}", _options.MqttHost, _options.MqttPort, commands);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    attempt++;
                    var delay = TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt)));
                    logger.LogWarning("MQTT connect failed ({Error}); retrying in {Delay}", ex.Message, delay);
                    await Task.Delay(delay, ct);
                    continue;
                }
            }

            // At the start of a session, when the model changes, and once a minute so that a stale retained message is corrected after a broker restart.
            if (_client.IsConnected && (DateTimeOffset.UtcNow >= presenceDue || announcedVersion != state.CurrentVersionId))
            {
                announcedVersion = state.CurrentVersionId;
                presenceDue = DateTimeOffset.UtcNow.AddMinutes(1);
                await PublishPresenceAsync(true, ct);
            }

            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }

        await worker;
        if (_client.IsConnected)
        {
            await PublishPresenceAsync(false, CancellationToken.None);
            await _client.DisconnectAsync(new MqttClientDisconnectOptions { Reason = MqttClientDisconnectOptionsReason.NormalDisconnection }, CancellationToken.None);
        }
    }

    public Task<bool> TryPublishProgressAsync(DeploymentProgress progress, CancellationToken ct) =>
        TryPublishAsync(EdgeTopics.DeploymentStatus(_options.DeviceCode), progress, AgentJsonContext.Default.DeploymentProgress, ct);

    /// <summary>False without a session: the caller then uses HTTPS.</summary>
    public Task<bool> TryPublishHeartbeatAsync(Heartbeat heartbeat, CancellationToken ct) =>
        TryPublishAsync(EdgeTopics.Heartbeat(_options.DeviceCode), heartbeat, AgentJsonContext.Default.Heartbeat, ct);

    public Task<TelemetryAck?> TryUploadAsync(InferenceTelemetryBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var id = Guid.CreateVersion7();
        return UploadAsync(id, () => TryPublishAsync(EdgeTopics.Inference(_options.DeviceCode), batch with { MessageId = id }, AgentJsonContext.Default.InferenceTelemetryBatch, ct), ct);
    }

    public Task<TelemetryAck?> TryUploadAsync(DeviceTelemetryBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var id = Guid.CreateVersion7();
        return UploadAsync(id, () => TryPublishAsync(EdgeTopics.Telemetry(_options.DeviceCode), batch with { MessageId = id }, AgentJsonContext.Default.DeviceTelemetryBatch, ct), ct);
    }

    private async Task<TelemetryAck?> UploadAsync(Guid id, Func<Task<bool>> publish, CancellationToken ct)
    {
        if (!_options.MqttTelemetry || !_client.IsConnected || DateTimeOffset.UtcNow < _telemetryPausedUntil)
        {
            return null;
        }

        var answer = new TaskCompletionSource<TelemetrySync>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answer;
        try
        {
            if (!await publish())
            {
                return null;
            }

            var result = await answer.Task.WaitAsync(_answerTimeout, ct);
            if (result.Ack is null)
            {
                logger.LogWarning("The platform did not store upload {MessageId} ({Error}); sending it over HTTPS", id, result.Error);
            }

            return result.Ack;
        }
        catch (TimeoutException)
        {
            // The broker works, but the platform is not listening on it. Asking again for every page would only add waiting time.
            _telemetryPausedUntil = DateTimeOffset.UtcNow + PauseAfterTimeout;
            logger.LogWarning("No answer to upload {MessageId} within {Timeout} s; telemetry goes over HTTPS for {Pause} minutes", id, _answerTimeout.TotalSeconds, PauseAfterTimeout.TotalMinutes);
            return null;
        }
        finally
        {
            _waiting.TryRemove(id, out _);
        }
    }

    private void Answer(byte[] payload)
    {
        try
        {
            if (JsonSerializer.Deserialize(payload, AgentJsonContext.Default.TelemetrySync) is { } answer && _waiting.TryGetValue(answer.MessageId, out var waiting))
            {
                waiting.TrySetResult(answer);
            }
        }
        catch (JsonException ex)
        {
            logger.LogWarning("Unreadable answer on the sync topic: {Error}", ex.Message);
        }
    }

    private async Task ExecuteCommandsAsync(ChannelReader<byte[]> commands, Func<byte[], CancellationToken, Task> onCommand, CancellationToken ct)
    {
        try
        {
            await foreach (var command in commands.ReadAllAsync(ct))
            {
                try
                {
                    await onCommand(command, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // One command that fails must not end the delivery of the next one, which may be the rollback.
                    logger.LogError(ex, "Command failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    private async Task<bool> TryPublishAsync<T>(string topic, T message, JsonTypeInfo<T> type, CancellationToken ct)
    {
        if (!_client.IsConnected || state.DeviceId is null)
        {
            return false;
        }

        try
        {
            await PublishAsync(topic, JsonSerializer.SerializeToUtf8Bytes(message, type), retain: false, ct);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Publishing on {Topic} failed: {Error}", topic, ex.Message);
            return false;
        }
    }

    private async Task PublishPresenceAsync(bool online, CancellationToken ct)
    {
        var presence = new Presence(online, AgentState.AgentVersion, state.CurrentVersionId, DateTimeOffset.UtcNow);
        try
        {
            await PublishAsync(EdgeTopics.Status(_options.DeviceCode), JsonSerializer.SerializeToUtf8Bytes(presence, AgentJsonContext.Default.Presence), retain: true, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("Presence publish failed: {Error}", ex.Message);
        }
    }

    private async Task PublishAsync(string topic, byte[] payload, bool retain, CancellationToken ct)
    {
        await _publishLock.WaitAsync(ct);
        try
        {
            var message = new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).WithRetainFlag(retain).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
            await _client.PublishAsync(message, ct);
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private MqttClientOptions BuildOptions()
    {
        var will = new Presence(false, AgentState.AgentVersion, state.CurrentVersionId, DateTimeOffset.UtcNow);
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(_options.MqttHost, _options.MqttPort)
            .WithProtocolVersion(MqttProtocolVersion.V500) // 3.1.1 cannot ask the broker to publish the last will on disconnect
            .WithClientId($"device-{_options.DeviceCode}")
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
            .WithWillTopic(EdgeTopics.Status(_options.DeviceCode))
            .WithWillPayload(JsonSerializer.SerializeToUtf8Bytes(will, AgentJsonContext.Default.Presence))
            .WithWillRetain()
            .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce);

        if (_options.MqttTls)
        {
            builder = builder.WithTlsOptions(tls =>
            {
                tls.UseTls();
                var certs = new X509Certificate2Collection();
                if (store.HasIdentity)
                {
                    certs.Add(store.LoadClientCertificate());
                }

                tls.WithClientCertificates(certs);
                if (_options.DangerousAcceptAnyServerCertificate)
                {
                    tls.WithCertificateValidationHandler(_ => true);
                }
                else
                {
                    var cas = ServerTrust.LoadPrivateCas(_options, store);
                    tls.WithCertificateValidationHandler(args => ServerTrust.IsTrusted(args.Certificate, args.Chain, args.SslPolicyErrors, cas));
                }
            });
        }

        return builder.Build();
    }

    public void Dispose()
    {
        _client.Dispose();
        _publishLock.Dispose();
    }
}
