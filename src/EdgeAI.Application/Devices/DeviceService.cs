using System.Linq.Expressions;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Devices;

public interface IDeviceService
{
    Task<PagedResult<DeviceSummaryDto>> ListAsync(DeviceListQuery query, CancellationToken ct);
    Task<DeviceDetailDto> GetAsync(Guid id, CancellationToken ct);
    Task<DeviceDetailDto> UpdateAsync(Guid id, UpdateDeviceRequest request, CancellationToken ct);
    /// <summary>Creates the device as Registered and returns its one-time registration key (see <see cref="CreateDeviceRequest"/>).</summary>
    Task<DeviceRegistrationDto> CreateAsync(CreateDeviceRequest request, CancellationToken ct);
    /// <summary>Revokes the device's certificates, takes it out of its groups and marks it Decommissioned; the row and its history stay.</summary>
    Task DecommissionAsync(Guid id, CancellationToken ct);
    Task<DeviceHealthDto> GetHealthAsync(Guid id, CancellationToken ct);
    /// <summary>Stores the configuration and pushes a Config command to the device.</summary>
    Task<DeviceConfigurationResultDto> SetConfigurationAsync(Guid id, AgentConfiguration configuration, CancellationToken ct);
    Task<DeviceDetailDto> SetStatusAsync(Guid id, SetDeviceStatusRequest request, CancellationToken ct);
    Task<IReadOnlyList<DeviceDeploymentDto>> ListDeploymentsAsync(Guid id, CancellationToken ct);
}

public sealed class DeviceService(IEdgeAiDbContext db, ICommandPublisher commands, ISystemConfigReader config, IAuditWriter audit, IEnrollmentTokenService tokens, ICurrentActor actor, TimeProvider clock) : IDeviceService
{
    private static readonly IReadOnlyDictionary<string, Expression<Func<Device, object>>> Sortable = new Dictionary<string, Expression<Func<Device, object>>>(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = d => d.Name,
        ["deviceCode"] = d => d.DeviceCode,
        ["status"] = d => d.Status,
        ["health"] = d => d.Health,
        ["lastSeenAt"] = d => d.LastSeenAt!,
        ["registeredAt"] = d => d.RegisteredAt,
        ["location"] = d => d.Location!,
    };

    public async Task<PagedResult<DeviceSummaryDto>> ListAsync(DeviceListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Decommissioned devices only when asked for by status.
        var devices = query.Status == DeviceStatus.Decommissioned ? db.Devices.WithDecommissioned() : db.Devices;
        var q = devices.AsNoTracking()
            .Include(d => d.DeviceClass)
            .Include(d => d.CurrentModelVersion).ThenInclude(v => v!.Model)
            .Include(d => d.GroupMappings).ThenInclude(m => m.Group)
            .AsQueryable();
        if (query.GroupId is { } groupId) q = q.Where(d => d.GroupMappings.Any(m => m.GroupId == groupId));
        if (query.ClassId is { } classId) q = q.Where(d => d.DeviceClassId == classId);
        if (!string.IsNullOrWhiteSpace(query.Location))
        {
            var loc = query.Location.Trim().ToUpperInvariant();
            q = q.Where(d => d.Location != null && d.Location.ToUpper().Contains(loc));
        }

        if (query.Status is { } status) q = q.Where(d => d.Status == status);
        if (query.Health is { } health) q = q.Where(d => d.Health == health);
        if (query.DataSource is { } source) q = q.Where(d => d.DataSource == source);
        if (query.ModelVersionId is { } versionId) q = q.Where(d => d.CurrentModelVersionId == versionId);
        if (!string.IsNullOrWhiteSpace(query.Project))
        {
            var project = query.Project.Trim().ToUpperInvariant();
            q = q.Where(d => d.Project != null && d.Project.ToUpper() == project);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToUpperInvariant();
            q = q.Where(d => d.Name.ToUpper().Contains(s) || d.DeviceCode.ToUpper().Contains(s) || (d.Location != null && d.Location.ToUpper().Contains(s))
                || (d.Hostname != null && d.Hostname.ToUpper().Contains(s)) || (d.Project != null && d.Project.ToUpper().Contains(s)));
        }

        var page = await q.ApplySort(query, Sortable, x => x.OrderBy(d => d.Name).ThenBy(d => d.Id)).ToPagedResultAsync(query, ct);
        var ids = page.Items.Select(d => d.Id).ToList();
        var latest = await db.DeviceLatestTelemetry.Where(t => ids.Contains(t.DeviceId)).ToDictionaryAsync(t => t.DeviceId, ct);
        return new PagedResult<DeviceSummaryDto>(page.Items.Select(d => DeviceMapping.ToSummary(d, latest.GetValueOrDefault(d.Id))).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<DeviceDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        // A decommissioned device can still be looked at; changing it is refused (the other loads do not see it).
        var device = await LoadDetailAsync(id, tracking: false, ct, withDecommissioned: true);
        return await ToDetailAsync(device, ct);
    }

    public async Task<DeviceRegistrationDto> CreateAsync(CreateDeviceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var code = request.DeviceCode.Trim();
        if (!await db.DeviceClasses.AnyAsync(c => c.Id == request.DeviceClassId, ct))
        {
            throw new NotFoundException("DeviceClass", request.DeviceClassId);
        }

        var now = clock.GetUtcNow();
        var device = await db.Devices.WithDecommissioned().Include(d => d.GroupMappings).SingleOrDefaultAsync(d => d.DeviceCode == code, ct);
        var from = device?.Status;
        if (device is not null && device.Status is not (DeviceStatus.Registered or DeviceStatus.Decommissioned))
        {
            throw new ConflictException($"The device code {code} is already in use by {device.Name}. Choose another code.");
        }

        var groupOrganisation = request.DeviceGroupId is { } gid
            ? await db.DeviceGroups.Where(g => g.Id == gid).Select(g => new { g.OrganisationId }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("DeviceGroup", gid)
            : null;
        if (device is null)
        {
            device = new Device
            {
                DeviceCode = code,
                Name = request.Name.Trim(),
                DeviceClassId = request.DeviceClassId,
                // Same rule as the registration key: the group's organisation, else the administrator's.
                OrganisationId = groupOrganisation?.OrganisationId ?? actor.OrganisationId,
                Status = DeviceStatus.Registered,
                Health = DeviceHealth.Unknown,
                Configuration = DeviceMapping.SerializeConfiguration(AgentConfiguration.Default),
                RegisteredAt = now,
            };
            db.Devices.Add(device);
        }

        // Registered again (new key) or brought back from decommissioning: it has no certificate, so its class may change.
        device.Name = request.Name.Trim();
        device.DeviceClassId = request.DeviceClassId;
        device.Location = string.IsNullOrWhiteSpace(request.Location) ? device.Location : request.Location.Trim();
        device.Project = string.IsNullOrWhiteSpace(request.Project) ? device.Project : request.Project.Trim();
        device.Status = DeviceStatus.Registered;
        device.DecommissionedAt = null;
        device.UpdatedAt = now;
        if (request.DeviceGroupId is { } groupId && device.GroupMappings.All(m => m.GroupId != groupId))
        {
            device.GroupMappings.Add(new DeviceGroupMapping { GroupId = groupId, AddedAt = now });
        }

        // An older key for the same code must not register the device after this one was handed out.
        await db.DeviceEnrollmentTokens
            .Where(t => t.DeviceCode == code && t.UsedAt == null && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await db.SaveChangesAsync(ct);
        var enrollment = await tokens.CreateAsync(new CreateEnrollmentTokenRequest(request.DeviceClassId, request.DeviceGroupId, $"Registration of {code}", request.TtlHours, code), ct);
        await audit.WriteAsync(new AuditEntry("device.create", "Device", device.Id, AuditOutcome.Success,
            new { device.DeviceCode, From = from, To = device.Status, device.Project, TokenId = enrollment.Id }), ct);
        var detail = await LoadDetailAsync(device.Id, tracking: false, ct);
        return new DeviceRegistrationDto(await ToDetailAsync(detail, ct), enrollment);
    }

    public async Task<DeviceDetailDto> UpdateAsync(Guid id, UpdateDeviceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var device = await LoadDetailAsync(id, tracking: true, ct);
        var before = new { device.Name, device.Location, device.Project };
        device.Name = request.Name.Trim();
        device.Location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        if (request.Project is not null)
        {
            device.Project = string.IsNullOrWhiteSpace(request.Project) ? null : request.Project.Trim();
        }

        device.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.update", "Device", id, AuditOutcome.Success, new { Before = before, After = new { device.Name, device.Location, device.Project } }), ct);
        return await ToDetailAsync(device, ct);
    }

    public async Task DecommissionAsync(Guid id, CancellationToken ct)
    {
        var device = await db.Devices.Include(d => d.Certificates).Include(d => d.GroupMappings).SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);
        var openTarget = await db.DeploymentTargets.AnyAsync(t => t.DeviceId == id && DeviceMapping.OpenTargetStatuses.Contains(t.Status) && DeviceMapping.ActiveCampaignStatuses.Contains(t.Campaign.Status), ct);
        if (openTarget)
        {
            throw new ConflictException("The device is a target of an active deployment campaign. Cancel or finish the campaign first.");
        }

        var now = clock.GetUtcNow();
        var revoked = 0;
        foreach (var cert in device.Certificates.Where(c => c.Status == CertificateStatus.Active))
        {
            cert.Status = CertificateStatus.Revoked;
            cert.RevokedAt = now;
            cert.RevocationReason = "Device decommissioned";
            revoked++;
        }

        // Out of every group, so no rollout reaches it; its telemetry, deployments and audit trail stay.
        var from = device.Status;
        var groups = device.GroupMappings.Count;
        device.GroupMappings.Clear();
        device.Status = DeviceStatus.Decommissioned;
        device.Health = DeviceHealth.Unknown;
        device.DecommissionedAt = now;
        device.UpdatedAt = now;
        await db.DeviceEnrollmentTokens
            .Where(t => t.DeviceCode == device.DeviceCode && t.UsedAt == null && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.decommission", "Device", id, AuditOutcome.Success, new { device.DeviceCode, From = from, CertificatesRevoked = revoked, GroupsLeft = groups }), ct);
    }

    public async Task<DeviceHealthDto> GetHealthAsync(Guid id, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().Include(d => d.Certificates).SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);
        var now = clock.GetUtcNow();
        var offlineAfter = await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct);
        var online = device.LastSeenAt is { } seen && seen > now.AddSeconds(-offlineAfter);
        var resources = await LastTelemetryAsync(id, ct);
        var active = await ActiveDeploymentAsync(id, ct);
        var cert = DeviceMapping.ActiveCertificate(device.Certificates, now);
        return new DeviceHealthDto(id, device.Status, device.Health, online, device.LastSeenAt, offlineAfter, resources, active, cert is null ? null : DeviceMapping.ToDto(cert), now);
    }

    public async Task<DeviceConfigurationResultDto> SetConfigurationAsync(Guid id, AgentConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);
        if ((configuration.SensorSource.Equals(SensorSources.Simulated, StringComparison.OrdinalIgnoreCase) || configuration.Simulation is { Any: true })
            && !await config.GetBoolAsync(SystemConfigKeys.SimulationAllowed, true, ct))
        {
            throw new Domain.Exceptions.BusinessRuleException("simulation_not_allowed", "This platform runs in real operating mode: generated sensor data and test faults are switched off (setting simulation.allowed).");
        }

        var now = clock.GetUtcNow();
        // A simulated disconnect or CPU spike is a one-time action: stored, it would start again at every agent restart.
        device.Configuration = DeviceMapping.SerializeConfiguration(configuration.Simulation is { } simulation
            ? configuration with { Simulation = simulation with { Disconnected = false, CpuSpike = false } }
            : configuration);
        device.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        var command = new DeviceCommand(CommandTypes.Config, Guid.CreateVersion7(), now, null, null, configuration);
        await commands.PublishAsync(id, command, ct);
        await audit.WriteAsync(new AuditEntry("device.configuration.push", "Device", id, AuditOutcome.Success, new { command.CommandId, configuration }), ct);
        return new DeviceConfigurationResultDto(id, configuration, command.CommandId, now);
    }

    public async Task<DeviceDetailDto> SetStatusAsync(Guid id, SetDeviceStatusRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var device = await LoadDetailAsync(id, tracking: true, ct);
        var now = clock.GetUtcNow();
        var from = device.Status;
        if (device.Status == DeviceStatus.Registered)
        {
            throw new BusinessRuleException("The device has not registered yet: maintenance applies to a device with an agent.");
        }

        if (request.Maintenance)
        {
            device.Status = DeviceStatus.Maintenance;
        }
        else if (device.Status == DeviceStatus.Maintenance)
        {
            var offlineAfter = await config.GetIntAsync(SystemConfigKeys.PresenceOfflineAfterSeconds, 90, ct);
            device.Status = device.LastSeenAt is { } seen && seen > now.AddSeconds(-offlineAfter) ? DeviceStatus.Online : DeviceStatus.Offline;
        }

        device.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.status.set", "Device", id, AuditOutcome.Success, new { From = from, To = device.Status, request.Reason }), ct);
        return await ToDetailAsync(device, ct);
    }

    public async Task<IReadOnlyList<DeviceDeploymentDto>> ListDeploymentsAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Devices.AnyAsync(d => d.Id == id, ct))
        {
            throw new NotFoundException("Device", id);
        }

        return await db.DeploymentTargets.AsNoTracking().Where(t => t.DeviceId == id)
            .OrderByDescending(t => t.Campaign.CreatedAt)
            .Select(t => new DeviceDeploymentDto(t.CampaignId, t.Campaign.Name, t.Campaign.Status, t.Campaign.ModelVersionId, t.Campaign.ModelVersion.Model.Name, t.Campaign.ModelVersion.Version,
                t.Wave, t.Status, t.LastError, t.HealthCheckLatencyMs, t.NotifiedAt, t.InstalledAt, t.HealthyAt, t.FailedAt, t.RolledBackAt, t.UpdatedAt))
            .ToListAsync(ct);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<Device> LoadDetailAsync(Guid id, bool tracking, CancellationToken ct, bool withDecommissioned = false)
    {
        var q = (withDecommissioned ? db.Devices.WithDecommissioned() : db.Devices)
            .Include(d => d.DeviceClass)
            .Include(d => d.CurrentModelVersion).ThenInclude(v => v!.Model)
            .Include(d => d.GroupMappings).ThenInclude(m => m.Group)
            .Include(d => d.Certificates)
            .AsQueryable();
        if (!tracking)
        {
            q = q.AsNoTracking();
        }

        return await q.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);
    }

    private async Task<DeviceDetailDto> ToDetailAsync(Device d, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cert = DeviceMapping.ActiveCertificate(d.Certificates, now) ?? d.Certificates.OrderByDescending(c => c.IssuedAt).FirstOrDefault();
        var telemetry = await LastTelemetryAsync(d.Id, ct);
        var active = await ActiveDeploymentAsync(d.Id, ct);
        return new DeviceDetailDto(
            d.Id, d.DeviceCode, d.Name, d.DeviceClassId, d.DeviceClass.Code, d.DeviceClass.Name, d.Location, d.Status, d.Health, d.LastSeenAt,
            d.AgentVersion, d.OsVersion, d.IpAddress, d.CurrentModelVersionId, d.CurrentModelVersion?.Model.Name, d.CurrentModelVersion?.Version,
            d.GroupMappings.Select(m => new DeviceGroupRefDto(m.GroupId, m.Group.Name)).OrderBy(g => g.Name).ToList(),
            DeviceMapping.ParseJsonObject(d.HardwareInfo),
            DeviceMapping.ParseConfiguration(d.Configuration),
            cert is null ? null : DeviceMapping.ToDto(cert),
            telemetry,
            active,
            d.RegisteredAt,
            d.UpdatedAt,
            d.LastHeartbeatAt,
            d.DataSource,
            d.TestFaults,
            d.Hostname,
            d.Project,
            d.DecommissionedAt);
    }

    private async Task<DeviceResourceSnapshotDto?> LastTelemetryAsync(Guid deviceId, CancellationToken ct)
    {
        var t = await db.DeviceTelemetry.AsNoTracking().Where(x => x.DeviceId == deviceId).OrderByDescending(x => x.CollectedAt).FirstOrDefaultAsync(ct);
        return t is null ? null : DeviceMapping.ToDto(t);
    }

    private async Task<ActiveDeploymentDto?> ActiveDeploymentAsync(Guid deviceId, CancellationToken ct)
    {
        var t = await db.DeploymentTargets.AsNoTracking().Include(x => x.Campaign)
            .Where(x => x.DeviceId == deviceId && DeviceMapping.ActiveCampaignStatuses.Contains(x.Campaign.Status))
            .OrderByDescending(x => x.UpdatedAt).FirstOrDefaultAsync(ct);
        return t is null ? null : DeviceMapping.ToActiveDeployment(t);
    }
}
