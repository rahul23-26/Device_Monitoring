using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Models;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.StateMachines;
using EdgeAI.Integration;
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
    /// <paramref name="runsNoModel"/>: the device says it runs nothing. If its last successful rollout made it run a version that
    /// is still Released, it gets that version again; the target stays Healthy and the history notes the restore.
    /// </summary>
    Task<DeviceCommand?> GetTargetAsync(Func<Guid, Uri> apiStreamUrl, bool runsNoModel, CancellationToken ct);
    /// <summary>
    /// Problems the calling device reports: one open error per device and code, repeats counted. A report the agent marks as fixed
    /// closes the open error of its code (Resolved, nobody named as resolver) and keeps what the agent did in the message.
    /// </summary>
    Task<int> ReportErrorsAsync(AgentErrorBatch batch, CancellationToken ct);
}

public sealed class AgentService(
    IEdgeAiDbContext db,
    ICurrentActor actor,
    IPresenceService presence,
    IDeploymentProgressHandler progressHandler,
    ITrustedSigningKeys trustedKeys,
    IObjectStorage storage,
    ISystemConfigReader config,
    INotificationPublisher notifications,
    TimeProvider clock) : IAgentService
{
    /// <summary>Reports per request; an agent keeps the rest for its next one.</summary>
    public const int MaxErrorReports = 100;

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

    public async Task<DeviceCommand?> GetTargetAsync(Func<Guid, Uri> apiStreamUrl, bool runsNoModel, CancellationToken ct)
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
        var deliver = false;
        if (target is not null)
        {
            var commanded = DeviceMapping.CommandedTargetStatuses.Contains(target.Status);
            deliver = target.Campaign.Status switch
            {
                CampaignStatus.InProgress or CampaignStatus.Canary => commanded,
                CampaignStatus.Successful => (commanded || IsMissedWhileOffline(target)) && target.Campaign.ModelVersion.Status == ModelVersionStatus.Released,
                _ => false,
            };
        }

        var restore = false;
        if (!deliver && runsNoModel)
        {
            target = await FindLostModelAsync(id, ct);
            restore = deliver = target is not null;
        }

        if (!deliver || target is null)
        {
            return null;
        }

        var campaign = target.Campaign;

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
        else if (restore && !await db.DeploymentHistory.AnyAsync(h => h.TargetId == target.Id && h.EventType == DeploymentEvents.TargetRestore && h.OccurredAt > now - RestoreNoteInterval, ct))
        {
            // The device asks every minute until the model runs: one note per attempt, not one per question.
            db.DeploymentHistory.Add(new DeploymentHistoryEntry
            {
                CampaignId = campaign.Id,
                TargetId = target.Id,
                EventType = DeploymentEvents.TargetRestore,
                FromStatus = nameof(TargetStatus.Healthy),
                ToStatus = nameof(TargetStatus.Healthy),
                ActorType = ActorType.Device,
                ActorId = id,
                Details = JsonDefaults.Serialize(new { Reason = "The device reports that it runs no model; the version of its last successful rollout is sent again.", campaign.ModelVersionId }),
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
    private static readonly TimeSpan RestoreNoteInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The target of the last successful rollout that made this device run the version the platform still records for it, when
    /// that version is still Released. Not while the device is in maintenance or has an open target in a running campaign: then
    /// the campaign decides what it installs.
    /// </summary>
    private async Task<DeploymentTarget?> FindLostModelAsync(Guid deviceId, CancellationToken ct)
    {
        if (await db.DeploymentTargets.AnyAsync(t => t.DeviceId == deviceId && DeviceMapping.OpenTargetStatuses.Contains(t.Status) && DeviceMapping.ActiveCampaignStatuses.Contains(t.Campaign.Status), ct))
        {
            return null;
        }

        return await db.DeploymentTargets
            .Include(t => t.Campaign).ThenInclude(c => c.ModelVersion)
            .Include(t => t.Device)
            .Where(t => t.DeviceId == deviceId && t.Status == TargetStatus.Healthy && t.Campaign.Status == CampaignStatus.Successful
                && t.Device.Status != DeviceStatus.Maintenance && t.Device.CurrentModelVersionId == t.Campaign.ModelVersionId
                && t.Campaign.ModelVersion.Status == ModelVersionStatus.Released)
            .OrderByDescending(t => t.Campaign.StartedAt)
            .FirstOrDefaultAsync(ct);
    }

    private static bool IsMissedWhileOffline(DeploymentTarget target) =>
        target.Status == TargetStatus.Skipped
        && target.NotifiedAt is not null
        && target.Device.Status != DeviceStatus.Maintenance
        && target.Device.CurrentModelVersionId != target.Campaign.ModelVersionId;

    public async Task<int> ReportErrorsAsync(AgentErrorBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Errors is null || batch.Errors.Count == 0)
        {
            return 0;
        }

        if (batch.Errors.Count > MaxErrorReports)
        {
            throw new BusinessRuleException("too_many_reports", $"At most {MaxErrorReports} reports per request.");
        }

        var id = DeviceId;
        var now = clock.GetUtcNow();
        var device = await db.Devices.AsNoTracking().Where(d => d.Id == id).Select(d => new { d.Name }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Device", id);
        var open = nameof(ResolutionStatus.Open);
        var resolved = nameof(ResolutionStatus.Resolved);
        var alerts = new List<NotificationDraft>();
        foreach (var report in batch.Errors)
        {
            var e = ErrorReportText.Clean(report, now);
            // Rows the change tracker already holds first: a batch may name the same code twice.
            var existing = db.DeviceErrors.Local.FirstOrDefault(r => r.DeviceId == id && r.Component == e.Component && r.ErrorCode == e.Code && r.ModelId == null && r.Resolution == open)
                           ?? await db.DeviceErrors.FirstOrDefaultAsync(r => r.DeviceId == id && r.Component == e.Component && r.ErrorCode == e.Code && r.ModelId == null && r.Resolution == open, ct);
            if (!e.Fixed)
            {
                if (existing is null)
                {
                    db.DeviceErrors.Add(NewRow(id, e, open, null));
                    if (e.Severity >= ErrorSeverity.Error)
                    {
                        alerts.Add(new NotificationDraft("device.error", e.Severity == ErrorSeverity.Critical ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                            $"{e.Category} error on {device.Name}", e.Message, "Device", id));
                    }
                }
                else
                {
                    Repeat(existing, e);
                }

                continue;
            }

            // Fixed: close the open error of this code. Without one, a fix of the last day is counted again instead of adding a row
            // for every crash the supervisor recovered from.
            var since = now.AddDays(-1);
            existing ??= db.DeviceErrors.Local.FirstOrDefault(r => r.DeviceId == id && r.Component == e.Component && r.ErrorCode == e.Code && r.ModelId == null && r.Resolution == resolved && r.ResolvedBy == null && r.LastOccurredAt >= since)
                         ?? await db.DeviceErrors.Where(r => r.DeviceId == id && r.Component == e.Component && r.ErrorCode == e.Code && r.ModelId == null && r.Resolution == resolved && r.ResolvedBy == null && r.LastOccurredAt >= since)
                             .OrderByDescending(r => r.LastOccurredAt).FirstOrDefaultAsync(ct);
            if (existing is null)
            {
                db.DeviceErrors.Add(NewRow(id, e, resolved, now));
            }
            else
            {
                Repeat(existing, e);
                existing.Resolution = resolved;
                existing.ResolvedBy = null;
                existing.ResolvedAt = now;
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var alert in alerts)
        {
            // One alert when an error starts; its repetitions are counted on the error, not sent again.
            await notifications.PublishAsync(alert, ct);
        }

        return batch.Errors.Count;

        DeviceError NewRow(Guid deviceId, ErrorReportText.Report e, string resolution, DateTimeOffset? resolvedAt) => new()
        {
            Id = Guid.CreateVersion7(),
            DeviceId = deviceId,
            Component = e.Component,
            Category = e.Category.ToString(),
            Severity = e.Severity.ToString(),
            ErrorCode = e.Code,
            OriginalError = e.Detail,
            Message = e.Message,
            OccurredAt = e.FirstAt,
            LastOccurredAt = e.LastAt,
            Occurrences = Math.Max(1, e.Count),
            CorrelationId = Guid.NewGuid().ToString("N"),
            Resolution = resolution,
            ResolvedAt = resolvedAt,
        };

        static void Repeat(DeviceError row, ErrorReportText.Report e)
        {
            row.Occurrences += e.Count;
            if (e.LastAt > row.LastOccurredAt)
            {
                row.LastOccurredAt = e.LastAt;
            }

            row.Message = e.Message;
            row.OriginalError = e.Detail;
            if (Enum.TryParse<ErrorSeverity>(row.Severity, out var known) && e.Severity > known)
            {
                row.Severity = e.Severity.ToString();
            }
        }
    }

    private async Task<ModelPackage> AuthorizedPackageAsync(Guid packageId, CancellationToken ct)
    {
        var id = DeviceId;
        var package = await db.ModelPackages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == packageId, ct) ?? throw new NotFoundException("ModelPackage", packageId);
        // A running campaign, a target reopened by a late device (catch-up) of a campaign that has succeeded, or the version
        // this device runs according to its last successful rollout (a device that lost its model fetches it again).
        var allowed = await db.DeploymentTargets.AsNoTracking().AnyAsync(t =>
            t.DeviceId == id
            && t.Campaign.ModelVersionId == package.ModelVersionId
            && ((DeviceMapping.ActiveCampaignStatuses.Contains(t.Campaign.Status) && t.Status != TargetStatus.Skipped)
                || (t.Campaign.Status == CampaignStatus.Successful && DeviceMapping.CommandedTargetStatuses.Contains(t.Status))
                || (t.Campaign.Status == CampaignStatus.Successful && t.Status == TargetStatus.Healthy && t.Device.CurrentModelVersionId == package.ModelVersionId
                    && t.Campaign.ModelVersion.Status == ModelVersionStatus.Released)), ct);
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
