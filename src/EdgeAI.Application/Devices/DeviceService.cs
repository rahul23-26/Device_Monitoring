using System.Linq.Expressions;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Devices;

public interface IDeviceService
{
    Task<PagedResult<DeviceSummaryDto>> ListAsync(DeviceListQuery query, CancellationToken ct);
    Task<DeviceDetailDto> GetAsync(Guid id, CancellationToken ct);
    Task<DeviceDetailDto> UpdateAsync(Guid id, UpdateDeviceRequest request, CancellationToken ct);
    /// <summary>Revokes the device's certificates and removes it from the registry (history cascades).</summary>
    Task DecommissionAsync(Guid id, CancellationToken ct);
    Task<DeviceHealthDto> GetHealthAsync(Guid id, CancellationToken ct);
    /// <summary>Stores the configuration and pushes a Config command to the device.</summary>
    Task<DeviceConfigurationResultDto> SetConfigurationAsync(Guid id, AgentConfiguration configuration, CancellationToken ct);
    Task<DeviceDetailDto> SetStatusAsync(Guid id, SetDeviceStatusRequest request, CancellationToken ct);
    Task<IReadOnlyList<DeviceDeploymentDto>> ListDeploymentsAsync(Guid id, CancellationToken ct);
}

public sealed class DeviceService(IEdgeAiDbContext db, ICommandPublisher commands, ISystemConfigReader config, IAuditWriter audit, TimeProvider clock) : IDeviceService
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
        var q = db.Devices.AsNoTracking()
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
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToUpperInvariant();
            q = q.Where(d => d.Name.ToUpper().Contains(s) || d.DeviceCode.ToUpper().Contains(s) || (d.Location != null && d.Location.ToUpper().Contains(s)));
        }

        var page = await q.ApplySort(query, Sortable, x => x.OrderBy(d => d.Name).ThenBy(d => d.Id)).ToPagedResultAsync(query, ct);
        var ids = page.Items.Select(d => d.Id).ToList();
        var latest = await db.DeviceLatestTelemetry.Where(t => ids.Contains(t.DeviceId)).ToDictionaryAsync(t => t.DeviceId, ct);
        return new PagedResult<DeviceSummaryDto>(page.Items.Select(d => DeviceMapping.ToSummary(d, latest.GetValueOrDefault(d.Id))).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<DeviceDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var device = await LoadDetailAsync(id, tracking: false, ct);
        return await ToDetailAsync(device, ct);
    }

    public async Task<DeviceDetailDto> UpdateAsync(Guid id, UpdateDeviceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var device = await LoadDetailAsync(id, tracking: true, ct);
        var before = new { device.Name, device.Location };
        device.Name = request.Name.Trim();
        device.Location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        device.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.update", "Device", id, AuditOutcome.Success, new { Before = before, After = new { device.Name, device.Location } }), ct);
        return await ToDetailAsync(device, ct);
    }

    public async Task DecommissionAsync(Guid id, CancellationToken ct)
    {
        var device = await db.Devices.Include(d => d.Certificates).SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);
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

        await db.SaveChangesAsync(ct);
        db.Devices.Remove(device);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.decommission", "Device", id, AuditOutcome.Success, new { device.DeviceCode, CertificatesRevoked = revoked }), ct);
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

    private async Task<Device> LoadDetailAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var q = db.Devices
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
            d.TestFaults);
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
