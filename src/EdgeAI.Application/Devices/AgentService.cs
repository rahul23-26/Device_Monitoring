using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Models;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Devices;

/// <summary>Endpoints an enrolled device calls over mTLS. The device id always comes from the certificate, never from the payload.</summary>
public interface IAgentService
{
    Task<AgentMeResponse> GetMeAsync(CancellationToken ct);
    Task HeartbeatAsync(Heartbeat heartbeat, CancellationToken ct);
    Task PingAsync(CancellationToken ct);
    /// <summary>Download link for a package, only when the calling device has an open target whose campaign ships that package.</summary>
    Task<DownloadLinkDto> GetPackageDownloadAsync(Guid packageId, Func<Guid, Uri> apiStreamUrl, CancellationToken ct);
    Task<StoredObject> OpenPackageAsync(Guid packageId, CancellationToken ct);
    Task ReportProgressAsync(Guid campaignId, DeploymentProgress progress, CancellationToken ct);
    /// <summary>
    /// Desired state: the deploy command that brings the calling device to the model it should run, or null when there is none.
    /// The latest campaign that included the device decides. While it runs, a device that was sent the command gets it again
    /// (lost message, platform restart). Once it has succeeded, a device that was skipped because it stayed offline past the
    /// grace period gets its target reopened and installs the version now, as long as that version is still Released.
    /// </summary>
    Task<DeviceCommand?> GetTargetAsync(Func<Guid, Uri> apiStreamUrl, CancellationToken ct);
}

public sealed class AgentService(
    IEdgeAiDbContext db,
    ICurrentActor actor,
    IPresenceService presence,
    IDeploymentProgressHandler progressHandler,
    ITrustedSigningKeys trustedKeys,
    IObjectStorage storage,
    ISystemConfigReader config,
    TimeProvider clock) : IAgentService
{
    private Guid DeviceId => actor.DeviceId ?? throw new UnauthorizedException("A device certificate is required.");

    public async Task<AgentMeResponse> GetMeAsync(CancellationToken ct)
    {
        var id = DeviceId;
        var now = clock.GetUtcNow();
        var device = await db.Devices.AsNoTracking().Include(d => d.Certificates).SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);
        var expected = await db.DeploymentTargets.AsNoTracking()
            .Where(t => t.DeviceId == id && DeviceMapping.OpenTargetStatuses.Contains(t.Status) && DeviceMapping.ActiveCampaignStatuses.Contains(t.Campaign.Status))
            .OrderByDescending(t => t.UpdatedAt)
            .Select(t => (Guid?)t.Campaign.ModelVersionId)
            .FirstOrDefaultAsync(ct);
        var keys = await trustedKeys.ListAsync(ct);
        var cert = DeviceMapping.ActiveCertificate(device.Certificates, now);
        await presence.MarkSeenAsync(id, new PresenceUpdate(true, null, null, actor.IpAddress), ct);
        return new AgentMeResponse(device.Id, device.DeviceCode, now, DeviceMapping.ParseConfiguration(device.Configuration),
            expected ?? device.CurrentModelVersionId, keys.Select(k => new TrustedKey(k.KeyId, k.PublicKeyPem)).ToList(), cert?.NotAfter ?? now);
    }

    public async Task HeartbeatAsync(Heartbeat heartbeat, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        await presence.MarkSeenAsync(DeviceId, new PresenceUpdate(true, heartbeat.AgentVersion, heartbeat.CurrentVersionId, actor.IpAddress, heartbeat), ct);
    }

    public Task PingAsync(CancellationToken ct) => presence.MarkSeenAsync(DeviceId, new PresenceUpdate(true, null, null, actor.IpAddress), ct);

    public async Task<DownloadLinkDto> GetPackageDownloadAsync(Guid packageId, Func<Guid, Uri> apiStreamUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(apiStreamUrl);
        var package = await AuthorizedPackageAsync(packageId, ct);
        var ttl = TimeSpan.FromSeconds(await config.GetIntAsync(SystemConfigKeys.PackageDownloadUrlTtlSeconds, 300, ct));
        var presigned = await storage.TryGetPresignedDownloadUrlAsync(package.PackageObjectKey, ttl, ct);
        return new DownloadLinkDto(presigned ?? apiStreamUrl(package.Id), clock.GetUtcNow() + ttl, package.PackageSha256, package.SizeBytes, package.Id);
    }

    public async Task<StoredObject> OpenPackageAsync(Guid packageId, CancellationToken ct)
    {
        var package = await AuthorizedPackageAsync(packageId, ct);
        return await storage.GetAsync(package.PackageObjectKey, ct);
    }

    public async Task ReportProgressAsync(Guid campaignId, DeploymentProgress progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (progress.CampaignId != campaignId)
        {
            throw new Domain.Exceptions.BusinessRuleException("campaign_mismatch", "The campaign id in the path and in the body differ.");
        }

        var id = DeviceId;
        await progressHandler.HandleAsync(id, progress, ct);
        await presence.MarkSeenAsync(id, new PresenceUpdate(true, null, null, actor.IpAddress), ct);
    }

    public async Task<DeviceCommand?> GetTargetAsync(Func<Guid, Uri> apiStreamUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(apiStreamUrl);
        var id = DeviceId;
        await presence.MarkSeenAsync(id, new PresenceUpdate(true, null, null, actor.IpAddress), ct);
        var target = await db.DeploymentTargets
            .Include(t => t.Campaign).ThenInclude(c => c.ModelVersion)
            .Include(t => t.Device)
            .Where(t => t.DeviceId == id && t.Campaign.StartedAt != null)
            .OrderByDescending(t => t.Campaign.StartedAt)
            .FirstOrDefaultAsync(ct);
        if (target is null)
        {
            return null;
        }

        var campaign = target.Campaign;
        var commanded = DeviceMapping.CommandedTargetStatuses.Contains(target.Status);
        var deliver = campaign.Status switch
        {
            CampaignStatus.InProgress or CampaignStatus.Canary => commanded,
            CampaignStatus.Successful => (commanded || IsMissedWhileOffline(target)) && campaign.ModelVersion.Status == ModelVersionStatus.Released,
            _ => false,
        };
        if (!deliver)
        {
            return null;
        }

        var package = await db.ModelPackages.AsNoTracking().SingleOrDefaultAsync(p => p.ModelVersionId == campaign.ModelVersionId && p.IsCurrent, ct);
        if (package is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        if (target.Status == TargetStatus.Skipped)
        {
            TargetStateMachine.EnsureTransition(target.Status, TargetStatus.Notified);
            var missedAt = target.NotifiedAt;
            target.Status = TargetStatus.Notified;
            target.NotifiedAt = now;
            target.LastError = null;
            target.UpdatedAt = now;
            db.DeploymentHistory.Add(new DeploymentHistoryEntry
            {
                CampaignId = campaign.Id,
                TargetId = target.Id,
                EventType = DeploymentEvents.TargetCatchUp,
                FromStatus = nameof(TargetStatus.Skipped),
                ToStatus = nameof(TargetStatus.Notified),
                ActorType = ActorType.Device,
                ActorId = id,
                Details = JsonDefaults.Serialize(new { Reason = "The device was offline during the campaign and asked for its target afterwards.", MissedCommandAt = missedAt, RunningVersionId = target.Device.CurrentModelVersionId }),
                OccurredAt = now,
            });
            await db.SaveChangesAsync(ct);
        }

        var ttl = TimeSpan.FromSeconds(Math.Max(300, await config.GetIntAsync(SystemConfigKeys.PackageDownloadUrlTtlSeconds, 300, ct)));
        var url = await storage.TryGetPresignedDownloadUrlAsync(package.PackageObjectKey, ttl, ct) ?? apiStreamUrl(package.Id);
        return new DeviceCommand(CommandTypes.Deploy, Guid.CreateVersion7(), now,
            new DeployCommand(campaign.Id, target.Id, package.Id, campaign.ModelVersionId, url.ToString(), package.PackageSha256, package.SizeBytes, campaign.MaxP95LatencyMs), null, null);
    }

    /// <summary>
    /// Sent the command but never answered before the grace period ran out, and not running the version some other way. A target
    /// skipped without a command (device in maintenance at the start) stays skipped: that was an operator's choice.
    /// </summary>
    private static bool IsMissedWhileOffline(DeploymentTarget target) =>
        target.Status == TargetStatus.Skipped
        && target.NotifiedAt is not null
        && target.Device.Status != DeviceStatus.Maintenance
        && target.Device.CurrentModelVersionId != target.Campaign.ModelVersionId;

    private async Task<ModelPackage> AuthorizedPackageAsync(Guid packageId, CancellationToken ct)
    {
        var id = DeviceId;
        var package = await db.ModelPackages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == packageId, ct) ?? throw new NotFoundException("ModelPackage", packageId);
        // A running campaign, or a target reopened by a late device (catch-up) of a campaign that has succeeded.
        var allowed = await db.DeploymentTargets.AsNoTracking().AnyAsync(t =>
            t.DeviceId == id
            && t.Campaign.ModelVersionId == package.ModelVersionId
            && ((DeviceMapping.ActiveCampaignStatuses.Contains(t.Campaign.Status) && t.Status != TargetStatus.Skipped)
                || (t.Campaign.Status == CampaignStatus.Successful && DeviceMapping.CommandedTargetStatuses.Contains(t.Status))), ct);
        if (!allowed)
        {
            throw new ForbiddenException("The device has no deployment target for this package.");
        }

        if (!package.IsCurrent)
        {
            throw new ConflictException("The package has been superseded; wait for a new deployment command.");
        }

        return package;
    }
}
