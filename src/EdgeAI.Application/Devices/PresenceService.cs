using EdgeAI.Application.Abstractions;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Application.Devices;

/// <summary>A sighting of a device: HTTP heartbeat, MQTT presence (retained + last will) or any telemetry upload.</summary>
public sealed record PresenceUpdate(bool Online, string? AgentVersion, Guid? CurrentVersionId, string? IpAddress);

public interface IPresenceService
{
    Task MarkSeenAsync(Guid deviceId, PresenceUpdate update, CancellationToken ct);

    /// <summary>Marks Online devices not seen within presence.offline_after_seconds as Offline. Returns how many changed.</summary>
    Task<int> SweepOfflineAsync(CancellationToken ct);
}

public sealed class PresenceService(IEdgeAiDbContext db, ISystemConfigReader config, TimeProvider clock, ILogger<PresenceService> logger) : IPresenceService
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
        if (update.CurrentVersionId is { } versionId && device.CurrentModelVersionId != versionId)
        {
            // Trust the device about what it runs only if the version exists; anything else is reported by progress/telemetry.
            if (await db.ModelVersions.AnyAsync(v => v.Id == versionId, ct))
            {
                device.CurrentModelVersionId = versionId;
            }
        }

        // Maintenance and DeploymentInProgress are operator/orchestrator-owned states; presence only toggles Online/Offline/Error.
        if (device.Status is DeviceStatus.Online or DeviceStatus.Offline or DeviceStatus.Error)
        {
            device.Status = update.Online ? DeviceStatus.Online : DeviceStatus.Offline;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<int> SweepOfflineAsync(CancellationToken ct)
    {
        var offlineAfter = await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct);
        var cutoff = clock.GetUtcNow().AddSeconds(-offlineAfter);
        var now = clock.GetUtcNow();
        var changed = await db.Devices
            .Where(d => d.Status == DeviceStatus.Online && (d.LastSeenAt == null || d.LastSeenAt < cutoff))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeviceStatus.Offline).SetProperty(d => d.UpdatedAt, now), ct);
        if (changed > 0)
        {
            logger.LogInformation("Presence sweep marked {Count} device(s) Offline (no sighting since {Cutoff:O})", changed, cutoff);
        }

        return changed;
    }
}
