using System.Buffers;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EdgeAI.EdgeAgent.Configuration;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Simulation;
using EdgeAI.Shared.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace EdgeAI.EdgeAgent.Commands;

/// <summary>
/// MQTT session with the platform broker (mTLS): subscribes to the device's command topic, publishes retained
/// presence with a Last-Will so the server marks the device Offline the moment the session drops, and publishes
/// deployment progress. Reconnects with backoff; the "disconnected" fault switch tears the session down on purpose.
/// </summary>
public sealed class MqttConnection(IOptions<AgentOptions> options, CertificateStore store, AgentState state, CommandDispatcher dispatcher, FaultInjection faults, ILogger<MqttConnection> logger) : ICommandChannel, IDisposable
{
    private readonly AgentOptions _options = options.Value;
    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private readonly SemaphoreSlim _publishLock = new(1, 1);

    public bool IsConnected => _client.IsConnected;

    public static string CommandsTopic(Guid deviceId) => $"edgeai/devices/{deviceId}/commands";

    public static string StatusTopic(Guid deviceId) => $"edgeai/devices/{deviceId}/status";

    public static string ProgressTopic(Guid deviceId, Guid campaignId) => $"edgeai/devices/{deviceId}/deployments/{campaignId}";

    public async Task RunAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.MqttHost))
        {
            logger.LogWarning("Agent:MqttHost is empty; commands cannot be received (HTTP heartbeat only)");
            return;
        }

        var deviceId = state.DeviceId ?? throw new InvalidOperationException("Device is not enrolled.");
        _client.ApplicationMessageReceivedAsync += async e =>
        {
            if (e.ApplicationMessage.Topic == CommandsTopic(deviceId))
            {
                await dispatcher.HandleAsync(e.ApplicationMessage.Payload.ToArray(), ct);
            }
        };

        var attempt = 0;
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
                    await _client.ConnectAsync(BuildOptions(deviceId), ct);
                    await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(CommandsTopic(deviceId), MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
                    await PublishPresenceAsync(deviceId, true, ct);
                    attempt = 0;
                    logger.LogInformation("MQTT connected to {Host}:{Port}, subscribed to {Topic}", _options.MqttHost, _options.MqttPort, CommandsTopic(deviceId));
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

            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            if (_client.IsConnected)
            {
                // Refresh presence periodically so a stale retained message is corrected after broker restarts.
                await PublishPresenceAsync(deviceId, true, ct);
            }
        }

        if (_client.IsConnected)
        {
            await PublishPresenceAsync(deviceId, false, CancellationToken.None);
            await _client.DisconnectAsync(new MqttClientDisconnectOptions { Reason = MqttClientDisconnectOptionsReason.NormalDisconnection }, CancellationToken.None);
        }
    }

    public async Task<bool> TryPublishProgressAsync(DeploymentProgress progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (!_client.IsConnected || state.DeviceId is not { } deviceId)
        {
            return false;
        }

        try
        {
            await PublishAsync(ProgressTopic(deviceId, progress.CampaignId), JsonSerializer.SerializeToUtf8Bytes(progress, AgentJsonContext.Default.DeploymentProgress), retain: false, ct);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("MQTT progress publish failed: {Error}", ex.Message);
            return false;
        }
    }

    private async Task PublishPresenceAsync(Guid deviceId, bool online, CancellationToken ct)
    {
        var presence = new Presence(online, AgentState.AgentVersion, state.CurrentVersionId, DateTimeOffset.UtcNow);
        try
        {
            await PublishAsync(StatusTopic(deviceId), JsonSerializer.SerializeToUtf8Bytes(presence, AgentJsonContext.Default.Presence), retain: true, ct);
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

    private MqttClientOptions BuildOptions(Guid deviceId)
    {
        var will = new Presence(false, AgentState.AgentVersion, state.CurrentVersionId, DateTimeOffset.UtcNow);
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(_options.MqttHost, _options.MqttPort)
            .WithClientId($"device-{_options.DeviceCode}")
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
            .WithWillTopic(StatusTopic(deviceId))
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
                    var ca = store.LoadCaChain();
                    if (!string.IsNullOrEmpty(_options.CaCertificateFile) && File.Exists(_options.CaCertificateFile))
                    {
                        ca.ImportFromPemFile(_options.CaCertificateFile);
                    }

                    if (ca.Count > 0)
                    {
                        tls.WithCertificateValidationHandler(args =>
                        {
                            using var chain = new X509Chain();
                            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                            chain.ChainPolicy.CustomTrustStore.AddRange(ca);
                            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                            using var leaf = new X509Certificate2(args.Certificate);
                            return chain.Build(leaf);
                        });
                    }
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
