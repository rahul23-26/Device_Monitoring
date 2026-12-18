using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Devices;

/// <summary>A sighting of a device: heartbeat, MQTT presence (retained + last will) or any telemetry upload. Heartbeat is set only for the first.</summary>
public sealed record PresenceUpdate(bool Online, string? AgentVersion, Guid? CurrentVersionId, string? IpAddress, Heartbeat? Heartbeat = null);

public interface IPresenceService
{
    Task MarkSeenAsync(Guid deviceId, PresenceUpdate update, CancellationToken ct);

    /// <summary>Marks Online devices not seen within presence.offline_after_seconds as Offline. Returns how many changed.</summary>
    Task<int> SweepOfflineAsync(CancellationToken ct);
}

public sealed class PresenceService(IEdgeAiDbContext db, ISystemConfigReader config, INotificationPublisher notifications, Registry.ICapabilityService capabilities, TimeProvider clock, ILogger<PresenceService> logger) : IPresenceService
{
    public async Task MarkSeenAsync(Guid deviceId, PresenceUpdate update, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);
        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        device.LastSeenAt = now;
        device.UpdatedAt = now;
        if (update.AgentVersion is not null) device.AgentVersion = update.AgentVersion;
        if (update.IpAddress is not null) device.IpAddress = update.IpAddress;
        if (update.Heartbeat is { } heartbeat)
        {
            device.LastHeartbeatAt = now;
            device.DataSource = DeviceMapping.ParseDataSource(heartbeat.SensorSource);
            device.TestFaults = heartbeat.TestFaults;
        }

        if (update.CurrentVersionId is { } versionId && device.CurrentModelVersionId != versionId)
        {
            // Trust the device about what it runs only if the version exists; anything else is reported by progress/telemetry.
            if (await db.ModelVersions.AnyAsync(v => v.Id == versionId, ct))
            {
                device.CurrentModelVersionId = versionId;
            }
        }

        // Maintenance and DeploymentInProgress are operator/orchestrator-owned states. Error (online but unhealthy) is
        // cleared by the health evaluation, not by a mere sighting.
        if (!update.Online && device.Status is DeviceStatus.Online or DeviceStatus.Error)
        {
            device.Status = DeviceStatus.Offline;
        }
        else if (update.Online && device.Status is DeviceStatus.Offline or DeviceStatus.Provisioning)
        {
            // Provisioning ends with the first real contact (heartbeat, telemetry, MQTT status) over mTLS.
            device.Status = DeviceStatus.Online;
        }

        await db.SaveChangesAsync(ct);
        if (update.Heartbeat?.Runtime is { } runtime)
        {
            // What the agent says about the runtime it carries is a discovered capability; it is written only when it changes.
            await capabilities.RecordDiscoveredAsync(deviceId, Registry.AgentFacts.FromRuntime(runtime), ct);
        }
    }

    public async Task<int> SweepOfflineAsync(CancellationToken ct)
    {
        var offlineAfter = await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct);
        var cutoff = clock.GetUtcNow().AddSeconds(-offlineAfter);
        var now = clock.GetUtcNow();
        // Only devices that report themselves are swept: a device read through an adapter is as alive as its connection, which its host records.
        var stale = await db.Devices.AsNoTracking()
            .Where(d => d.IntegrationMode == Domain.Entities.DeviceIntegrationMode.NativeEdgeAgent && (d.Status == DeviceStatus.Online || d.Status == DeviceStatus.Error) && (d.LastSeenAt == null || d.LastSeenAt < cutoff))
            .OrderBy(d => d.DeviceCode).Select(d => new { d.Id, d.DeviceCode }).ToListAsync(ct);
        if (stale.Count == 0)
        {
            return 0;
        }

        // Checked again in the update: a device may have reported since the list was read.
        var ids = stale.Select(d => d.Id).ToList();
        var changed = await db.Devices
            .Where(d => ids.Contains(d.Id) && (d.Status == DeviceStatus.Online || d.Status == DeviceStatus.Error) && (d.LastSeenAt == null || d.LastSeenAt < cutoff))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeviceStatus.Offline).SetProperty(d => d.UpdatedAt, now), ct);
        if (changed > 0)
        {
            // One alert per sweep: a network outage would otherwise raise one per device.
            var names = string.Join(", ", stale.Take(10).Select(d => d.DeviceCode)) + (stale.Count > 10 ? $" and {stale.Count - 10} more" : string.Empty);
            await notifications.PublishAsync(new NotificationDraft("device.offline", NotificationSeverity.Warning, $"{changed} device(s) went offline",
                $"No contact for {offlineAfter} s: {names}.", "Device", stale.Count == 1 ? stale[0].Id : null), ct);
            logger.LogInformation("Presence sweep marked {Count} device(s) Offline (no sighting since {Cutoff:O})", changed, cutoff);
        }

        return changed;
    }
}
