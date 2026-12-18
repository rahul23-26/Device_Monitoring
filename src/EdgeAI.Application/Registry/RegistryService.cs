using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Integration;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Registry;

public interface IRegistryService
{
    Task<IReadOnlyList<DeviceCategoryDto>> CategoriesAsync(CancellationToken ct);
    Task<DeviceCategoryDto> SaveCategoryAsync(Guid? id, SaveCategoryRequest request, CancellationToken ct);
    Task<DeviceTypeDto> SaveTypeAsync(Guid? id, SaveDeviceTypeRequest request, CancellationToken ct);
    Task<IReadOnlyList<ManufacturerDto>> ManufacturersAsync(CancellationToken ct);
    Task<ManufacturerDto> SaveManufacturerAsync(Guid? id, SaveManufacturerRequest request, CancellationToken ct);
    Task<IReadOnlyList<ProjectDto>> ProjectsAsync(CancellationToken ct);
    Task<ProjectDto> SaveProjectAsync(Guid? id, SaveProjectRequest request, CancellationToken ct);
    Task AddToProjectAsync(Guid projectId, ProjectDeviceRequest request, CancellationToken ct);
    Task RemoveFromProjectAsync(Guid projectId, Guid deviceId, CancellationToken ct);
    Task<PagedResult<RegistryDeviceDto>> DevicesAsync(RegistryQuery query, CancellationToken ct);
    Task<RegistryDeviceDetailDto> DeviceAsync(Guid id, CancellationToken ct);
    Task<RegistryDeviceDetailDto> RegisterAsync(AddRegistryDeviceRequest request, CancellationToken ct);
    Task<RegistryDeviceDetailDto> UpdateProfileAsync(Guid id, UpdateDeviceProfileRequest request, CancellationToken ct);
    Task<RegistryDeviceDetailDto> AddRelationshipAsync(Guid childId, AddRelationshipRequest request, CancellationToken ct);
    Task RemoveRelationshipAsync(Guid childId, Guid relationshipId, CancellationToken ct);
    Task<RegistryDeviceDetailDto> SetCapabilityAsync(Guid id, SetCapabilityRequest request, CancellationToken ct);
    Task RemoveCapabilityAsync(Guid id, string name, CancellationToken ct);
}

/// <summary>Categories, types, manufacturers, projects and the registry view of devices. Nothing here knows a category by name: they are rows.</summary>
public sealed class RegistryService(IEdgeAiDbContext db, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : IRegistryService
{
    public const string NoRuntimeClass = "NO_RUNTIME";

    public static string ModeCode(DeviceIntegrationMode mode) => ((IntegrationMode)(int)mode).Code();

    public static DeviceIntegrationMode ParseMode(string code) =>
        IntegrationModes.TryParse(code, out var mode) ? (DeviceIntegrationMode)(int)mode : throw new BusinessRuleException("unknown_integration_mode", $"Unknown integration mode '{code}'.");

    public async Task<IReadOnlyList<DeviceCategoryDto>> CategoriesAsync(CancellationToken ct)
    {
        var counts = await db.Devices.Where(d => d.DeviceTypeId != null).GroupBy(d => d.DeviceTypeId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var categories = await db.DeviceCategories.AsNoTracking().Include(c => c.Types).OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        return [.. categories.Select(c => new DeviceCategoryDto(c.Id, c.Code, c.Name, c.Description, c.SortOrder, c.IsActive,
            [.. c.Types.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => ToDto(t, counts.GetValueOrDefault(t.Id)))]))];
    }

    public async Task<DeviceCategoryDto> SaveCategoryAsync(Guid? id, SaveCategoryRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.DeviceCategories.AnyAsync(c => c.Code == code && c.Id != id, ct))
        {
            throw new ConflictException($"A category with the code '{code}' already exists.");
        }

        DeviceCategory category;
        if (id is null)
        {
            category = new DeviceCategory { Code = code, Name = request.Name.Trim() };
            db.DeviceCategories.Add(category);
        }
        else
        {
            category = await db.DeviceCategories.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("DeviceCategory", id.Value);
            category.Code = code;
            category.Name = request.Name.Trim();
        }

        category.Description = Clean(request.Description);
        category.SortOrder = request.SortOrder;
        category.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(id is null ? "device_category.create" : "device_category.update", "DeviceCategory", category.Id, AuditOutcome.Success, new { category.Code, category.Name, category.IsActive }), ct);
        return (await CategoriesAsync(ct)).Single(c => c.Id == category.Id);
    }

    public async Task<DeviceTypeDto> SaveTypeAsync(Guid? id, SaveDeviceTypeRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var code = request.Code.Trim().ToUpperInvariant();
        if (!await db.DeviceCategories.AnyAsync(c => c.Id == request.CategoryId, ct))
        {
            throw new NotFoundException("DeviceCategory", request.CategoryId);
        }

        if (await db.DeviceTypes.AnyAsync(t => t.Code == code && t.Id != id, ct))
        {
            throw new ConflictException($"A device type with the code '{code}' already exists.");
        }

        DeviceType type;
        if (id is null)
        {
            type = new DeviceType { Code = code, Name = request.Name.Trim(), CategoryId = request.CategoryId };
            db.DeviceTypes.Add(type);
        }
        else
        {
            type = await db.DeviceTypes.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("DeviceType", id.Value);
            type.Code = code;
            type.Name = request.Name.Trim();
            type.CategoryId = request.CategoryId;
        }

        type.DefaultIntegrationMode = ParseMode(request.DefaultIntegrationMode);
        type.Description = Clean(request.Description);
        type.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(id is null ? "device_type.create" : "device_type.update", "DeviceType", type.Id, AuditOutcome.Success, new { type.Code, type.Name, type.IsActive }), ct);
        return ToDto(type, await db.Devices.CountAsync(d => d.DeviceTypeId == type.Id, ct));
    }

    public async Task<IReadOnlyList<ManufacturerDto>> ManufacturersAsync(CancellationToken ct) =>
        await db.Manufacturers.AsNoTracking().OrderBy(m => m.Name).Select(m => new ManufacturerDto(m.Id, m.Name, m.Website, m.Notes, db.Devices.Count(d => d.ManufacturerId == m.Id))).ToListAsync(ct);

    public async Task<ManufacturerDto> SaveManufacturerAsync(Guid? id, SaveManufacturerRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name.Trim();
        if (await db.Manufacturers.AnyAsync(m => m.Name == name && m.Id != id, ct))
        {
            throw new ConflictException($"The manufacturer '{name}' already exists.");
        }

        Manufacturer manufacturer;
        if (id is null)
        {
            manufacturer = new Manufacturer { Name = name };
            db.Manufacturers.Add(manufacturer);
        }
        else
        {
            manufacturer = await db.Manufacturers.SingleOrDefaultAsync(m => m.Id == id, ct) ?? throw new NotFoundException("Manufacturer", id.Value);
            manufacturer.Name = name;
        }

        manufacturer.Website = Clean(request.Website);
        manufacturer.Notes = Clean(request.Notes);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(id is null ? "manufacturer.create" : "manufacturer.update", "Manufacturer", manufacturer.Id, AuditOutcome.Success, new { manufacturer.Name }), ct);
        return new ManufacturerDto(manufacturer.Id, manufacturer.Name, manufacturer.Website, manufacturer.Notes, await db.Devices.CountAsync(d => d.ManufacturerId == manufacturer.Id, ct));
    }

    public async Task<IReadOnlyList<ProjectDto>> ProjectsAsync(CancellationToken ct) =>
        await db.Projects.AsNoTracking().OrderBy(p => p.Name)
            .Select(p => new ProjectDto(p.Id, p.Code, p.Name, p.Customer, p.Description, p.OrganisationId, p.IsActive, p.Devices.Count, p.CreatedAt)).ToListAsync(ct);

    public async Task<ProjectDto> SaveProjectAsync(Guid? id, SaveProjectRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Projects.IgnoreQueryFilters().AnyAsync(p => p.Code == code && p.Id != id, ct))
        {
            throw new ConflictException($"A project with the code '{code}' already exists.");
        }

        // A user of an organisation creates projects of that organisation only, whatever the request says.
        var organisation = actor.OrganisationId ?? request.OrganisationId;
        if (organisation is { } org && !await db.Organisations.AnyAsync(o => o.Id == org, ct))
        {
            throw new NotFoundException("Organisation", org);
        }

        var now = clock.GetUtcNow();
        Project project;
        if (id is null)
        {
            project = new Project { Code = code, Name = request.Name.Trim(), CreatedAt = now };
            db.Projects.Add(project);
        }
        else
        {
            project = await db.Projects.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Project", id.Value);
            project.Code = code;
            project.Name = request.Name.Trim();
        }

        project.Customer = Clean(request.Customer);
        project.Description = Clean(request.Description);
        project.OrganisationId = organisation;
        project.IsActive = request.IsActive;
        project.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(id is null ? "project.create" : "project.update", "Project", project.Id, AuditOutcome.Success, new { project.Code, project.Name, project.IsActive }), ct);
        return (await ProjectsAsync(ct)).Single(p => p.Id == project.Id);
    }

    public async Task AddToProjectAsync(Guid projectId, ProjectDeviceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var project = await db.Projects.SingleOrDefaultAsync(p => p.Id == projectId, ct) ?? throw new NotFoundException("Project", projectId);
        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == request.DeviceId, ct) ?? throw new NotFoundException("Device", request.DeviceId);
        if (project.OrganisationId != device.OrganisationId)
        {
            throw new BusinessRuleException("project_organisation_mismatch", "The device belongs to another organisation than the project.");
        }

        var membership = await db.ProjectDevices.SingleOrDefaultAsync(m => m.ProjectId == projectId && m.DeviceId == device.Id, ct);
        if (membership is null)
        {
            membership = new ProjectDevice { ProjectId = projectId, DeviceId = device.Id, AddedAt = clock.GetUtcNow() };
            db.ProjectDevices.Add(membership);
        }

        membership.Site = Clean(request.Site);
        membership.Location = Clean(request.Location);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("project.device_add", "Project", projectId, AuditOutcome.Success, new { device.DeviceCode, membership.Site, membership.Location }), ct);
    }

    public async Task RemoveFromProjectAsync(Guid projectId, Guid deviceId, CancellationToken ct)
    {
        var membership = await db.ProjectDevices.SingleOrDefaultAsync(m => m.ProjectId == projectId && m.DeviceId == deviceId, ct) ?? throw new NotFoundException("ProjectDevice", deviceId);
        db.ProjectDevices.Remove(membership);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("project.device_remove", "Project", projectId, AuditOutcome.Success, new { deviceId }), ct);
    }

    public async Task<PagedResult<RegistryDeviceDto>> DevicesAsync(RegistryQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var devices = db.Devices.AsNoTracking();
        if (query.ProjectId is { } project)
        {
            devices = devices.Where(d => db.ProjectDevices.Any(m => m.ProjectId == project && m.DeviceId == d.Id));
        }

        if (query.CategoryId is { } category)
        {
            devices = devices.Where(d => d.DeviceType != null && d.DeviceType.CategoryId == category);
        }

        if (query.DeviceTypeId is { } type)
        {
            devices = devices.Where(d => d.DeviceTypeId == type);
        }

        if (!string.IsNullOrWhiteSpace(query.IntegrationMode))
        {
            var mode = ParseMode(query.IntegrationMode);
            devices = devices.Where(d => d.IntegrationMode == mode);
        }

        if (query.GatewayId is { } gateway)
        {
            devices = devices.Where(d => db.DeviceRelationships.Any(r => r.ChildDeviceId == d.Id && r.ParentDeviceId == gateway && r.Type == DeviceRelationshipType.Gateway));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var text = query.Search.Trim().ToUpperInvariant();
            devices = devices.Where(d => d.Name.ToUpper().Contains(text) || d.DeviceCode.ToUpper().Contains(text) || (d.SerialNumber != null && d.SerialNumber.ToUpper().Contains(text)));
        }

        var page = await Rows(devices.OrderBy(d => d.Name).ThenBy(d => d.Id)).ToPagedResultAsync(query, ct);
        return new PagedResult<RegistryDeviceDto>([.. page.Items.Select(r => r.ToDto())], page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<RegistryDeviceDetailDto> DeviceAsync(Guid id, CancellationToken ct)
    {
        var row = await Rows(db.Devices.AsNoTracking().Where(d => d.Id == id)).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Device", id);
        var projects = await db.ProjectDevices.AsNoTracking().Where(m => m.DeviceId == id).OrderBy(m => m.Project.Name)
            .Select(m => new ProjectMembershipDto(m.ProjectId, m.Project.Code, m.Project.Name, m.Site, m.Location)).ToListAsync(ct);
        var parents = await db.DeviceRelationships.AsNoTracking().Where(r => r.ChildDeviceId == id)
            .Select(r => new { r.Id, r.Parent.DeviceCode, r.Parent.Name, DeviceId = r.ParentDeviceId, r.Type, r.Parent.IntegrationMode, r.Parent.Status }).ToListAsync(ct);
        var children = await db.DeviceRelationships.AsNoTracking().Where(r => r.ParentDeviceId == id).OrderBy(r => r.Child.Name)
            .Select(r => new { r.Id, r.Child.DeviceCode, r.Child.Name, DeviceId = r.ChildDeviceId, r.Type, r.Child.IntegrationMode, r.Child.Status }).ToListAsync(ct);
        var capabilities = await db.DeviceCapabilities.AsNoTracking().Where(c => c.DeviceId == id).OrderBy(c => c.Name).ToListAsync(ct);
        var protocols = await db.DeviceProtocols.AsNoTracking().Where(p => p.DeviceId == id).OrderBy(p => p.Protocol).Select(p => p.Protocol).ToListAsync(ct);
        var connection = await db.DeviceConnections.AsNoTracking().Where(c => c.DeviceId == id)
            .Select(c => new ConnectionDto(c.AdapterKey, c.GatewayDeviceId, c.State, c.ConnectedSince, c.LastReadingAt, c.LastErrorAt, c.LastErrorCode, c.Reconnects, c.ReadErrors, c.Timeouts, c.SamplingGaps, c.ReadingsPublished, c.BadReadings, c.UpdatedAt))
            .SingleOrDefaultAsync(ct);
        return new RegistryDeviceDetailDto(row.ToDto(), projects,
            [.. parents.Select(r => new RelatedDeviceDto(r.Id, r.DeviceId, r.DeviceCode, r.Name, r.Type.ToString(), ModeCode(r.IntegrationMode), r.Status.ToString()))],
            [.. children.Select(r => new RelatedDeviceDto(r.Id, r.DeviceId, r.DeviceCode, r.Name, r.Type.ToString(), ModeCode(r.IntegrationMode), r.Status.ToString()))],
            [.. capabilities.Select(c => new CapabilityDto(c.Name, c.Value, c.Source.ToString(), c.RecordedAt))], protocols, connection);
    }

    public async Task<RegistryDeviceDetailDto> RegisterAsync(AddRegistryDeviceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var code = request.DeviceCode.Trim();
        if (await db.Devices.IgnoreQueryFilters().AnyAsync(d => d.DeviceCode == code, ct))
        {
            throw new ConflictException($"A device with the code '{code}' already exists.");
        }

        var type = await db.DeviceTypes.SingleOrDefaultAsync(t => t.Id == request.DeviceTypeId && t.IsActive, ct) ?? throw new NotFoundException("DeviceType", request.DeviceTypeId);
        if (request.ManufacturerId is { } maker && !await db.Manufacturers.AnyAsync(m => m.Id == maker, ct))
        {
            throw new NotFoundException("Manufacturer", maker);
        }

        var deviceClass = await db.DeviceClasses.SingleOrDefaultAsync(c => c.Code == NoRuntimeClass, ct)
            ?? throw new BusinessRuleException("no_runtime_class_missing", "The device class NO_RUNTIME is missing. Run the seed script 004_device_taxonomy.sql.");
        var now = clock.GetUtcNow();
        var device = new Device
        {
            DeviceCode = code,
            Name = request.Name.Trim(),
            DeviceClassId = deviceClass.Id,
            DeviceTypeId = type.Id,
            ManufacturerId = request.ManufacturerId,
            ModelNumber = Clean(request.ModelNumber),
            SerialNumber = Clean(request.SerialNumber),
            FirmwareVersion = Clean(request.FirmwareVersion),
            ConnectionType = Clean(request.ConnectionType),
            Location = Clean(request.Location),
            IntegrationMode = ParseMode(request.IntegrationMode),
            OrganisationId = actor.OrganisationId,
            // Nothing has been heard from the device yet: it is offline and its health is unknown until an adapter reads it.
            Status = DeviceStatus.Offline,
            Health = DeviceHealth.Unknown,
            RegisteredAt = now,
            UpdatedAt = now,
        };
        db.Devices.Add(device);
        foreach (var protocol in (request.Protocols ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            db.DeviceProtocols.Add(new DeviceProtocol { DeviceId = device.Id, Protocol = protocol, Source = CapabilitySource.Administrator, RecordedAt = now });
        }

        // A device that cannot run a model says so from the start; the compatibility check relies on it.
        db.DeviceCapabilities.Add(new DeviceCapability { DeviceId = device.Id, Name = CapabilityNames.LocalAiExecution, Value = "false", Source = CapabilitySource.Administrator, RecordedAt = now, RecordedBy = actor.UserId });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.register", "Device", device.Id, AuditOutcome.Success, new { device.DeviceCode, Type = type.Code, Mode = request.IntegrationMode }), ct);

        if (request.ProjectId is { } project)
        {
            await AddToProjectAsync(project, new ProjectDeviceRequest(device.Id, null, device.Location), ct);
        }

        if (request.GatewayDeviceId is { } gateway)
        {
            await AddRelationshipAsync(device.Id, new AddRelationshipRequest(gateway, nameof(DeviceRelationshipType.Gateway), null), ct);
        }

        return await DeviceAsync(device.Id, ct);
    }

    public async Task<RegistryDeviceDetailDto> UpdateProfileAsync(Guid id, UpdateDeviceProfileRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var device = await db.Devices.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Device", id);
        if (request.DeviceTypeId is { } type && !await db.DeviceTypes.AnyAsync(t => t.Id == type, ct))
        {
            throw new NotFoundException("DeviceType", type);
        }

        if (request.ManufacturerId is { } maker && !await db.Manufacturers.AnyAsync(m => m.Id == maker, ct))
        {
            throw new NotFoundException("Manufacturer", maker);
        }

        var now = clock.GetUtcNow();
        device.DeviceTypeId = request.DeviceTypeId;
        device.ManufacturerId = request.ManufacturerId;
        device.ModelNumber = Clean(request.ModelNumber);
        device.SerialNumber = Clean(request.SerialNumber);
        device.FirmwareVersion = Clean(request.FirmwareVersion);
        device.ConnectionType = Clean(request.ConnectionType);
        device.UpdatedAt = now;
        if (request.Protocols is { } protocols)
        {
            var wanted = protocols.Select(p => p.Trim()).Where(p => p.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existing = await db.DeviceProtocols.Where(p => p.DeviceId == id).ToListAsync(ct);
            db.DeviceProtocols.RemoveRange(existing.Where(p => p.Source != CapabilitySource.Discovered && !wanted.Contains(p.Protocol)));
            foreach (var protocol in wanted.Where(w => !existing.Any(e => string.Equals(e.Protocol, w, StringComparison.OrdinalIgnoreCase))))
            {
                db.DeviceProtocols.Add(new DeviceProtocol { DeviceId = id, Protocol = protocol, Source = CapabilitySource.Administrator, RecordedAt = now });
            }
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.profile_update", "Device", id, AuditOutcome.Success, new { device.DeviceCode }), ct);
        return await DeviceAsync(id, ct);
    }

    public async Task<RegistryDeviceDetailDto> AddRelationshipAsync(Guid childId, AddRelationshipRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.TryParse<DeviceRelationshipType>(request.Type, true, out var type) || !Enum.IsDefined(type))
        {
            throw new BusinessRuleException("unknown_relationship_type", "The relationship type must be Gateway or PartOf.");
        }

        if (childId == request.ParentDeviceId)
        {
            throw new BusinessRuleException("relationship_to_itself", "A device cannot be its own gateway or part.");
        }

        var child = await db.Devices.SingleOrDefaultAsync(d => d.Id == childId, ct) ?? throw new NotFoundException("Device", childId);
        var parent = await db.Devices.SingleOrDefaultAsync(d => d.Id == request.ParentDeviceId, ct) ?? throw new NotFoundException("Device", request.ParentDeviceId);
        if (child.OrganisationId != parent.OrganisationId)
        {
            throw new BusinessRuleException("relationship_organisation_mismatch", "Both devices must belong to the same organisation.");
        }

        if (type == DeviceRelationshipType.Gateway)
        {
            if (parent.IntegrationMode != DeviceIntegrationMode.NativeEdgeAgent)
            {
                throw new BusinessRuleException("gateway_needs_agent", $"{parent.Name} does not run the Edge AI agent and cannot be a gateway.");
            }

            if (await db.DeviceRelationships.AnyAsync(r => r.ChildDeviceId == childId && r.Type == DeviceRelationshipType.Gateway, ct))
            {
                throw new ConflictException($"{child.Name} already has a gateway. Remove that link first.");
            }
        }

        // No circles: the parent must not already be below the child.
        var below = new HashSet<Guid> { childId };
        var frontier = new List<Guid> { childId };
        while (frontier.Count > 0)
        {
            var current = frontier;
            var next = await db.DeviceRelationships.Where(r => current.Contains(r.ParentDeviceId)).Select(r => r.ChildDeviceId).ToListAsync(ct);
            frontier = [.. next.Where(below.Add)];
        }

        if (below.Contains(parent.Id))
        {
            throw new BusinessRuleException("relationship_circle", $"{parent.Name} is already below {child.Name}.");
        }

        if (await db.DeviceRelationships.AnyAsync(r => r.ChildDeviceId == childId && r.ParentDeviceId == parent.Id && r.Type == type, ct))
        {
            throw new ConflictException("This relationship already exists.");
        }

        var now = clock.GetUtcNow();
        db.DeviceRelationships.Add(new DeviceRelationship { ChildDeviceId = childId, ParentDeviceId = parent.Id, Type = type, Notes = Clean(request.Notes), CreatedAt = now });
        if (type == DeviceRelationshipType.Gateway && !await db.Gateways.AnyAsync(g => g.DeviceId == parent.Id, ct))
        {
            db.Gateways.Add(new Gateway { DeviceId = parent.Id, UpdatedAt = now });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.relationship_add", "Device", childId, AuditOutcome.Success, new { Parent = parent.DeviceCode, Type = type.ToString() }), ct);
        return await DeviceAsync(childId, ct);
    }

    public async Task RemoveRelationshipAsync(Guid childId, Guid relationshipId, CancellationToken ct)
    {
        var relationship = await db.DeviceRelationships.SingleOrDefaultAsync(r => r.Id == relationshipId && r.ChildDeviceId == childId, ct) ?? throw new NotFoundException("DeviceRelationship", relationshipId);
        db.DeviceRelationships.Remove(relationship);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.relationship_remove", "Device", childId, AuditOutcome.Success, new { relationship.ParentDeviceId, Type = relationship.Type.ToString() }), ct);
    }

    public async Task<RegistryDeviceDetailDto> SetCapabilityAsync(Guid id, SetCapabilityRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!await db.Devices.AnyAsync(d => d.Id == id, ct))
        {
            throw new NotFoundException("Device", id);
        }

        var capability = await db.DeviceCapabilities.SingleOrDefaultAsync(c => c.DeviceId == id && c.Name == request.Name, ct);
        if (capability is null)
        {
            capability = new DeviceCapability { DeviceId = id, Name = request.Name, Value = request.Value };
            db.DeviceCapabilities.Add(capability);
        }

        capability.Value = request.Value.Trim();
        capability.Source = Enum.Parse<CapabilitySource>(request.Source);
        capability.RecordedAt = clock.GetUtcNow();
        capability.RecordedBy = actor.UserId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.capability_set", "Device", id, AuditOutcome.Success, new { request.Name, request.Value, request.Source }), ct);
        return await DeviceAsync(id, ct);
    }

    public async Task RemoveCapabilityAsync(Guid id, string name, CancellationToken ct)
    {
        var capability = await db.DeviceCapabilities.SingleOrDefaultAsync(c => c.DeviceId == id && c.Name == name, ct) ?? throw new NotFoundException("DeviceCapability", id);
        db.DeviceCapabilities.Remove(capability);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("device.capability_remove", "Device", id, AuditOutcome.Success, new { name }), ct);
    }

    private sealed record Row(
        Guid Id, string DeviceCode, string Name, DeviceIntegrationMode Mode, DeviceStatus Status, DeviceHealth Health, Guid? CategoryId, string? Category, Guid? DeviceTypeId, string? DeviceType,
        Guid? ManufacturerId, string? Manufacturer, string? ModelNumber, string? SerialNumber, string? FirmwareVersion, string? ConnectionType, string? Location, string? OsVersion,
        DeviceDataSource DataSource, DateTimeOffset? LastSeenAt, DateTimeOffset RegisteredAt, Guid? GatewayId, string? GatewayName, int ChildCount)
    {
        public RegistryDeviceDto ToDto() => new(Id, DeviceCode, Name, ModeCode(Mode), Status.ToString(), Health.ToString(), CategoryId, Category, DeviceTypeId, DeviceType, ManufacturerId, Manufacturer,
            ModelNumber, SerialNumber, FirmwareVersion, ConnectionType, Location, OsVersion, DataSource.ToString(), LastSeenAt, RegisteredAt, GatewayId, GatewayName, ChildCount);
    }

    private IQueryable<Row> Rows(IQueryable<Device> devices) => devices.Select(d => new Row(
        d.Id, d.DeviceCode, d.Name, d.IntegrationMode, d.Status, d.Health,
        d.DeviceType == null ? (Guid?)null : d.DeviceType.CategoryId, d.DeviceType == null ? null : d.DeviceType.Category.Name, d.DeviceTypeId, d.DeviceType == null ? null : d.DeviceType.Name,
        d.ManufacturerId, d.Manufacturer == null ? null : d.Manufacturer.Name, d.ModelNumber, d.SerialNumber, d.FirmwareVersion, d.ConnectionType, d.Location, d.OsVersion, d.DataSource, d.LastSeenAt, d.RegisteredAt,
        db.DeviceRelationships.Where(r => r.ChildDeviceId == d.Id && r.Type == DeviceRelationshipType.Gateway).Select(r => (Guid?)r.ParentDeviceId).FirstOrDefault(),
        db.DeviceRelationships.Where(r => r.ChildDeviceId == d.Id && r.Type == DeviceRelationshipType.Gateway).Select(r => r.Parent.Name).FirstOrDefault(),
        db.DeviceRelationships.Count(r => r.ParentDeviceId == d.Id)));

    private static DeviceTypeDto ToDto(DeviceType t, int devices) => new(t.Id, t.CategoryId, t.Code, t.Name, ModeCode(t.DefaultIntegrationMode), t.Description, t.IsActive, devices);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
