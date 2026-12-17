using System.Buffers;
using System.Text.Json;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Shared.Agent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace EdgeAI.Infrastructure.Messaging;

/// <summary>
/// Listens to what devices publish: presence (including the last will, which marks a device Offline the moment its
/// session drops) and deployment progress. The sender is taken from the topic, so the broker must allow each device
/// to publish only below its own code (access rules in infrastructure/docker/mosquitto/acl).
/// </summary>
public sealed class MqttDeviceBridge(IOptions<MqttOptions> options, IServiceScopeFactory scopes, ILogger<MqttDeviceBridge> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        using var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += e => HandleAsync(e.ApplicationMessage.Topic, e.ApplicationMessage.Payload.ToArray(), stoppingToken);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!client.IsConnected)
                {
                    try
                    {
                        await client.ConnectAsync(MqttCommandPublisher.BuildOptions(settings, settings.ClientId + "-bridge-" + Environment.MachineName), stoppingToken);
                        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                            .WithTopicFilter("edgeai/devices/+/status", MqttQualityOfServiceLevel.AtLeastOnce)
                            .WithTopicFilter("edgeai/devices/+/deployments/+", MqttQualityOfServiceLevel.AtLeastOnce).Build(), stoppingToken);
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

    /// <summary>A message that cannot be applied is logged and dropped; it must not stop the messages behind it.</summary>
    internal async Task HandleAsync(string topic, byte[] payload, CancellationToken ct)
    {
        var parts = topic.Split('/');
        if (parts.Length < 4)
        {
            return;
        }

        try
        {
            using var scope = scopes.CreateScope();
            var code = parts[2];
            var deviceId = await scope.ServiceProvider.GetRequiredService<EdgeAiDbContext>().Devices.Where(d => d.DeviceCode == code).Select(d => d.Id).SingleOrDefaultAsync(ct);
            if (deviceId == Guid.Empty)
            {
                return;
            }

            var presence = scope.ServiceProvider.GetRequiredService<IPresenceService>();
            if (parts is [_, _, _, "status"] && JsonSerializer.Deserialize(payload, AgentJsonContext.Default.Presence) is { } status)
            {
                await presence.MarkSeenAsync(deviceId, new PresenceUpdate(status.Online, status.AgentVersion, status.CurrentVersionId, null), ct);
            }
            else if (parts is [_, _, _, "deployments", var campaign] && Guid.TryParse(campaign, out var campaignId)
                && JsonSerializer.Deserialize(payload, AgentJsonContext.Default.DeploymentProgress) is { } progress && progress.CampaignId == campaignId)
            {
                await scope.ServiceProvider.GetRequiredService<IDeploymentProgressHandler>().HandleAsync(deviceId, progress, ct);
                await presence.MarkSeenAsync(deviceId, new PresenceUpdate(true, null, null, null), ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Message on {Topic} could not be applied", topic);
        }
    }
}
