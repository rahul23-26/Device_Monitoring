using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Devices;

public interface IDeviceGroupService
{
    Task<IReadOnlyList<DeviceGroupDto>> ListAsync(CancellationToken ct);
    Task<DeviceGroupDto> GetAsync(Guid id, CancellationToken ct);
    Task<DeviceGroupDto> CreateAsync(CreateDeviceGroupRequest request, CancellationToken ct);
    Task<DeviceGroupDto> UpdateAsync(Guid id, UpdateDeviceGroupRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<DeviceGroupDto> AddDevicesAsync(Guid id, AddGroupDevicesRequest request, CancellationToken ct);
    Task<DeviceGroupDto> RemoveDeviceAsync(Guid id, Guid deviceId, CancellationToken ct);
}

public interface IDeviceClassService
{
    Task<IReadOnlyList<DeviceClassDto>> ListAsync(CancellationToken ct);
}

public sealed class DeviceClassService(IEdgeAiDbContext db) : IDeviceClassService
{
    public async Task<IReadOnlyList<DeviceClassDto>> ListAsync(CancellationToken ct)
    {
        var counts = await db.Devices.AsNoTracking().GroupBy(d => d.DeviceClassId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var classes = await db.DeviceClasses.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct);
        return classes.Select(c => new DeviceClassDto(c.Id, c.Code, c.Name, c.Architecture, c.SupportedFormats.ToList(), c.MinMemoryMb, c.SupportsLocalPythonRuntime, c.Description, counts.GetValueOrDefault(c.Id))).ToList();
    }
}

public sealed class DeviceGroupService(IEdgeAiDbContext db, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IDeviceGroupService
{
    public async Task<IReadOnlyList<DeviceGroupDto>> ListAsync(CancellationToken ct)
    {
        var groups = await db.DeviceGroups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);
        var members = await db.DeviceGroupMappings.AsNoTracking()
            .Select(m => new { m.GroupId, m.Device.Status, m.Device.Health })
            .ToListAsync(ct);
        var byGroup = members.ToLookup(m => m.GroupId);
        return groups.Select(g => ToDto(g, byGroup[g.Id].Select(m => (m.Status, m.Health)))).ToList();
    }

    public async Task<DeviceGroupDto> GetAsync(Guid id, CancellationToken ct)
    {
        var group = await db.DeviceGroups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("DeviceGroup", id);
        return await WithCountsAsync(group, ct);
    }

    public async Task<DeviceGroupDto> CreateAsync(CreateDeviceGroupRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name.Trim();
        if (await db.DeviceGroups.AnyAsync(g => g.Name == name, ct))
        {
            throw new ConflictException($"A device group named '{name}' already exists.");
        }

        var now = clock.GetUtcNow();
        var group = new DeviceGroup { Name = name, Description = request.Description, OrganisationId = actor.OrganisationId, CreatedAt = now, UpdatedAt = now };
        db.DeviceGroups.Add(group);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.group.create", "DeviceGroup", group.Id, AuditOutcome.Success, new { group.Name }), ct);
        return ToDto(group, []);
    }

    public async Task<DeviceGroupDto> UpdateAsync(Guid id, UpdateDeviceGroupRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var group = await db.DeviceGroups.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("DeviceGroup", id);
        var name = request.Name.Trim();
        if (await db.DeviceGroups.AnyAsync(g => g.Name == name && g.Id != id, ct))
        {
            throw new ConflictException($"A device group named '{name}' already exists.");
        }

        group.Name = name;
        group.Description = request.Description;
        group.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.group.update", "DeviceGroup", id, AuditOutcome.Success, new { group.Name }), ct);
        return await WithCountsAsync(group, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var group = await db.DeviceGroups.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("DeviceGroup", id);
        var referenced = await db.DeploymentCampaignGroups.AnyAsync(cg => cg.DeviceGroupId == id && DeviceMapping.ActiveCampaignStatuses.Contains(cg.Campaign.Status), ct);
        if (referenced)
        {
            throw new ConflictException("The group is referenced by an active deployment campaign and cannot be deleted.");
        }

        db.DeviceGroups.Remove(group);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.group.delete", "DeviceGroup", id, AuditOutcome.Success, new { group.Name }), ct);
    }

    public async Task<DeviceGroupDto> AddDevicesAsync(Guid id, AddGroupDevicesRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var group = await db.DeviceGroups.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("DeviceGroup", id);
        var ids = request.DeviceIds.Distinct().ToList();
        var existing = await db.Devices.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToListAsync(ct);
        var missing = ids.Except(existing).ToList();
        if (missing.Count > 0)
        {
            throw new NotFoundException("Device", missing[0]);
        }

        var already = await db.DeviceGroupMappings.AsNoTracking().Where(m => m.GroupId == id && ids.Contains(m.DeviceId)).Select(m => m.DeviceId).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var added = ids.Except(already).ToList();
        foreach (var deviceId in added)
        {
            db.DeviceGroupMappings.Add(new DeviceGroupMapping { GroupId = id, DeviceId = deviceId, AddedAt = now });
        }

        group.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.group.add_devices", "DeviceGroup", id, AuditOutcome.Success, new { Added = added, AlreadyMembers = already }), ct);
        return await WithCountsAsync(group, ct);
    }

    public async Task<DeviceGroupDto> RemoveDeviceAsync(Guid id, Guid deviceId, CancellationToken ct)
    {
        var group = await db.DeviceGroups.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("DeviceGroup", id);
        var mapping = await db.DeviceGroupMappings.SingleOrDefaultAsync(m => m.GroupId == id && m.DeviceId == deviceId, ct)
            ?? throw new NotFoundException($"Device '{deviceId}' is not a member of group '{id}'.");
        db.DeviceGroupMappings.Remove(mapping);
        group.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.group.remove_device", "DeviceGroup", id, AuditOutcome.Success, new { DeviceId = deviceId }), ct);
        return await WithCountsAsync(group, ct);
    }

    private async Task<DeviceGroupDto> WithCountsAsync(DeviceGroup group, CancellationToken ct)
    {
        var members = await db.DeviceGroupMappings.AsNoTracking().Where(m => m.GroupId == group.Id).Select(m => new { m.Device.Status, m.Device.Health }).ToListAsync(ct);
        return ToDto(group, members.Select(m => (m.Status, m.Health)));
    }

    private static DeviceGroupDto ToDto(DeviceGroup g, IEnumerable<(DeviceStatus Status, DeviceHealth Health)> members)
    {
        var list = members.ToList();
        var status = list.GroupBy(m => m.Status).ToDictionary(x => x.Key.ToString(), x => x.Count());
        var health = list.GroupBy(m => m.Health).ToDictionary(x => x.Key.ToString(), x => x.Count());
        return new DeviceGroupDto(g.Id, g.Name, g.Description, list.Count, status, health, g.CreatedAt, g.UpdatedAt);
    }
}
