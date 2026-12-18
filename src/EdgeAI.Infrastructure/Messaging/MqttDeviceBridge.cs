using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Telemetry;
using EdgeAI.Domain.Enums;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Shared.Agent;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace EdgeAI.Infrastructure.Messaging;

/// <summary>
/// Listens to what devices publish: heartbeats, telemetry, inference windows, presence (including the last will, which
/// marks a device Offline the moment its session drops) and deployment status. The sender is taken from the topic, so the
/// broker must allow each device to publish only below its own code (access rules in infrastructure/docker/mosquitto).
/// Uploads are answered on the device's sync topic after they are committed; only then does the device delete them.
/// </summary>
public sealed class MqttDeviceBridge(IOptions<MqttOptions> options, IServiceScopeFactory scopes, BrokerStatus status, TimeProvider clock, ILogger<MqttDeviceBridge> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The broker admits devices by the certificates of the device authority. A local authority is created on first use;
    /// asking for it here means its certificate exists as soon as the platform runs, before the first device registers,
    /// so the broker can be configured and started right away.
    /// </summary>
    private async Task EnsureDeviceAuthorityAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ICertificateAuthority>().GetCaChainPemAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The device certificate authority is not available yet; it is asked again when the first device registers");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        await EnsureDeviceAuthorityAsync(stoppingToken);
        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += async e =>
        {
            if (await HandleAsync(e.ApplicationMessage.Topic, e.ApplicationMessage.Payload.ToArray(), stoppingToken) is { } reply)
            {
                await ReplyAsync(client, reply, stoppingToken);
            }
        };
        client.DisconnectedAsync += _ =>
        {
            status.Set(connected: false);
            return Task.CompletedTask;
        };
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!client.IsConnected)
                {
                    try
                    {
                        await client.ConnectAsync(MqttCommandPublisher.BuildOptions(settings, settings.ClientId + "-bridge-" + Environment.MachineName), stoppingToken);
                        var subscriptions = new MqttClientSubscribeOptionsBuilder();
                        foreach (var topic in EdgeTopics.FromAllDevices)
                        {
                            subscriptions.WithTopicFilter(topic, MqttQualityOfServiceLevel.AtLeastOnce);
                        }

                        await client.SubscribeAsync(subscriptions.Build(), stoppingToken);
                        status.Set(connected: true);
                        logger.LogInformation("Listening to devices on {Host}:{Port}", settings.Host, settings.Port);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Broker connection failed ({Error}); retrying", ex.Message);
                    }
                }

                await Task.Delay(RetryDelay, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
    }

    /// <summary>
    /// A message that cannot be applied is logged and dropped; it must not stop the messages behind it. Returns the answer
    /// to an upload, also when storing failed: the device then sends the items over HTTPS without waiting for a timeout.
    /// </summary>
    internal async Task<(string Topic, TelemetrySync Answer)?> HandleAsync(string topic, byte[] payload, CancellationToken ct)
    {
        if (!EdgeTopics.TryParse(topic, out var code, out var level))
        {
            return null;
        }

        try
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var now = clock.GetUtcNow();
            // The broker accepts a certificate until it expires; the platform also refuses a device whose certificate was revoked.
            var deviceId = await services.GetRequiredService<EdgeAiDbContext>().Devices
                .Where(d => d.DeviceCode == code && d.Certificates.Any(c => c.Status == CertificateStatus.Active && c.NotAfter > now))
                .Select(d => d.Id).SingleOrDefaultAsync(ct);
            if (deviceId == Guid.Empty)
            {
                logger.LogWarning("Message on {Topic} ignored: no device with a valid certificate has this code", topic);
                return null;
            }

            var presence = services.GetRequiredService<IPresenceService>();
            switch (level)
            {
                case EdgeTopics.HeartbeatLevel:
                    var heartbeat = Read(payload, AgentJsonContext.Default.Heartbeat);
                    await presence.MarkSeenAsync(deviceId, new PresenceUpdate(true, heartbeat.AgentVersion, heartbeat.CurrentVersionId, null, heartbeat), ct);
                    break;
                case EdgeTopics.StatusLevel:
                    var state = Read(payload, AgentJsonContext.Default.Presence);
                    await presence.MarkSeenAsync(deviceId, new PresenceUpdate(state.Online, state.AgentVersion, state.CurrentVersionId, null), ct);
                    break;
                case EdgeTopics.DeploymentStatusLevel:
                    await services.GetRequiredService<IDeploymentProgressHandler>().HandleAsync(deviceId, Read(payload, AgentJsonContext.Default.DeploymentProgress), ct);
                    await presence.MarkSeenAsync(deviceId, new PresenceUpdate(true, null, null, null), ct);
                    break;
                case EdgeTopics.InferenceLevel:
                    var windows = Read(payload, AgentJsonContext.Default.InferenceTelemetryBatch);
                    return await StoreAsync(code, windows.MessageId, () => Ingest(services, deviceId, code).IngestInferenceAsync(windows, ct), ct);
                case EdgeTopics.TelemetryLevel:
                    var samples = Read(payload, AgentJsonContext.Default.DeviceTelemetryBatch);
                    return await StoreAsync(code, samples.MessageId, () => Ingest(services, deviceId, code).IngestDeviceAsync(samples, ct), ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Message on {Topic} could not be applied", topic);
        }

        return null;
    }

    private async Task<(string Topic, TelemetrySync Answer)?> StoreAsync(string code, Guid? messageId, Func<Task<TelemetryAck>> store, CancellationToken ct)
    {
        if (messageId is not { } id)
        {
            throw new JsonException("messageId is required: without it the device cannot match the answer.");
        }

        try
        {
            return (EdgeTopics.Sync(code), new TelemetrySync(id, await store(), null));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Upload {MessageId} of device {DeviceCode} could not be stored", id, code);
            return (EdgeTopics.Sync(code), new TelemetrySync(id, null, ex is ValidationException ? "invalid" : "unavailable"));
        }
    }

    private async Task ReplyAsync(IMqttClient client, (string Topic, TelemetrySync Answer) reply, CancellationToken ct)
    {
        try
        {
            await client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(reply.Topic)
                .WithPayload(JsonSerializer.SerializeToUtf8Bytes(reply.Answer, AgentJsonContext.Default.TelemetrySync))
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The device sends the same items again; they are recognised by their ids.
            logger.LogWarning("Answer on {Topic} could not be sent: {Error}", reply.Topic, ex.Message);
        }
    }

    /// <summary>The same service the HTTPS endpoint uses, acting for the device named by the topic.</summary>
    private static TelemetryIngestService Ingest(IServiceProvider services, Guid deviceId, string code) =>
        ActivatorUtilities.CreateInstance<TelemetryIngestService>(services, new BrokerDevice(deviceId, code));

    private static T Read<T>(byte[] payload, JsonTypeInfo<T> type) where T : class =>
        JsonSerializer.Deserialize(payload, type) ?? throw new JsonException("The message is empty.");

    private sealed class BrokerDevice(Guid deviceId, string code) : ICurrentActor
    {
        public ActorType ActorType => ActorType.Device;
        public Guid? UserId => null;
        public Guid? DeviceId => deviceId;
        public Guid? OrganisationId => null;
        public string? Name => code;
        public string? IpAddress => null; // the broker hides it; the address of the last HTTPS request is kept
        public string? UserAgent => null;
        public string? RequestId => null;
        public bool HasPermission(string permissionCode) => false;
    }
}
