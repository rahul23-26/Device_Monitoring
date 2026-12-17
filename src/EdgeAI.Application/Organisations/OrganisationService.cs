using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Organisations;

public sealed record OrganisationDto(Guid Id, string Code, string Name, bool IsActive, int UserCount, int DeviceCount, int GroupCount, DateTimeOffset CreatedAt);

public sealed record CreateOrganisationRequest(string Code, string Name);

public sealed record UpdateOrganisationRequest(string Name, bool IsActive);

/// <summary>Moves whole device groups, with the devices in them, to an organisation.</summary>
public sealed record AssignGroupsRequest(IReadOnlyList<Guid> DeviceGroupIds);

public sealed class CreateOrganisationRequestValidator : AbstractValidator<CreateOrganisationRequest>
{
    public CreateOrganisationRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(32).Matches("^[A-Za-z0-9-]+$").WithMessage("Use letters, digits and dashes.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
    }
}

public sealed class UpdateOrganisationRequestValidator : AbstractValidator<UpdateOrganisationRequest>
{
    public UpdateOrganisationRequestValidator() => RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
}

public sealed class AssignGroupsRequestValidator : AbstractValidator<AssignGroupsRequest>
{
    public AssignGroupsRequestValidator() => RuleFor(x => x.DeviceGroupIds).NotEmpty().Must(g => g is null || g.Count <= 100).WithMessage("At most 100 groups.");
}

public interface IOrganisationService
{
    Task<IReadOnlyList<OrganisationDto>> ListAsync(CancellationToken ct);
    Task<OrganisationDto> CreateAsync(CreateOrganisationRequest request, CancellationToken ct);
    Task<OrganisationDto> UpdateAsync(Guid id, UpdateOrganisationRequest request, CancellationToken ct);
    Task<OrganisationDto> AssignGroupsAsync(Guid id, AssignGroupsRequest request, CancellationToken ct);
}

public sealed class OrganisationService(IEdgeAiDbContext db, IAuditWriter audit, TimeProvider clock) : IOrganisationService
{
    public async Task<IReadOnlyList<OrganisationDto>> ListAsync(CancellationToken ct) => await Project(db.Organisations.AsNoTracking().OrderBy(o => o.Name)).ToListAsync(ct);

    public async Task<OrganisationDto> CreateAsync(CreateOrganisationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Organisations.AnyAsync(o => o.Code == code, ct))
        {
            throw new ConflictException($"An organisation with the code '{code}' already exists.");
        }

        var now = clock.GetUtcNow();
        var organisation = new Organisation { Code = code, Name = request.Name.Trim(), CreatedAt = now, UpdatedAt = now };
        db.Organisations.Add(organisation);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("organisation.create", "Organisation", organisation.Id, AuditOutcome.Success, new { organisation.Code, organisation.Name }), ct);
        return await GetAsync(organisation.Id, ct);
    }

    public async Task<OrganisationDto> UpdateAsync(Guid id, UpdateOrganisationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var organisation = await LoadAsync(id, ct);
        var now = clock.GetUtcNow();
        organisation.Name = request.Name.Trim();
        organisation.IsActive = request.IsActive;
        organisation.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        if (!request.IsActive)
        {
            // Nobody of a suspended organisation can renew a session; access tokens run out within minutes.
            await db.RefreshTokens.Where(t => t.User.OrganisationId == id && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        }

        await audit.WriteAsync(new AuditEntry("organisation.update", "Organisation", id, AuditOutcome.Success, new { organisation.Name, organisation.IsActive }), ct);
        return await GetAsync(id, ct);
    }

    public async Task<OrganisationDto> AssignGroupsAsync(Guid id, AssignGroupsRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await LoadAsync(id, ct);
        var ids = request.DeviceGroupIds.Distinct().ToList();
        var groups = await db.DeviceGroups.Where(g => ids.Contains(g.Id)).ToListAsync(ct);
        if (groups.Count != ids.Count)
        {
            throw new NotFoundException("DeviceGroup", ids.Except(groups.Select(g => g.Id)).First());
        }

        // A device in a second group that stays elsewhere would be reachable from two organisations.
        var shared = await db.Devices.Where(d => d.GroupMappings.Any(m => ids.Contains(m.GroupId)) && d.GroupMappings.Any(m => !ids.Contains(m.GroupId) && m.Group.OrganisationId != id))
            .Select(d => d.DeviceCode).OrderBy(c => c).Take(5).ToListAsync(ct);
        if (shared.Count > 0)
        {
            throw new Domain.Exceptions.BusinessRuleException("device_in_other_group", "These devices are also in a group outside this organisation: " + string.Join(", ", shared));
        }

        var devices = await db.Devices.Where(d => d.GroupMappings.Any(m => ids.Contains(m.GroupId))).ToListAsync(ct);
        foreach (var group in groups)
        {
            group.OrganisationId = id;
        }

        foreach (var device in devices)
        {
            device.OrganisationId = id;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("organisation.assign_groups", "Organisation", id, AuditOutcome.Success, new { Groups = groups.Select(g => g.Name), Devices = devices.Count }), ct);
        return await GetAsync(id, ct);
    }

    private async Task<Organisation> LoadAsync(Guid id, CancellationToken ct) => await db.Organisations.SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Organisation", id);

    private async Task<OrganisationDto> GetAsync(Guid id, CancellationToken ct) => await Project(db.Organisations.AsNoTracking().Where(o => o.Id == id)).SingleAsync(ct);

    private IQueryable<OrganisationDto> Project(IQueryable<Organisation> q) => q.Select(o => new OrganisationDto(o.Id, o.Code, o.Name, o.IsActive,
        db.Users.Count(u => u.OrganisationId == o.Id), db.Devices.Count(d => d.OrganisationId == o.Id), db.DeviceGroups.Count(g => g.OrganisationId == o.Id), o.CreatedAt));
}
