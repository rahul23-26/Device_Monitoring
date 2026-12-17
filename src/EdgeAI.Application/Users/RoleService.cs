using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Users;

public interface IRoleService
{
    Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken ct);
    Task<RoleDto> CreateAsync(CreateRoleRequest request, CancellationToken ct);
    Task<RoleDto> SetPermissionsAsync(Guid id, SetPermissionsRequest request, CancellationToken ct);
    Task<IReadOnlyList<PermissionDto>> ListPermissionsAsync(CancellationToken ct);
}

public sealed class RoleService(IEdgeAiDbContext db, IAuditWriter audit) : IRoleService
{
    public async Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken ct) =>
        await db.Roles.AsNoTracking().OrderBy(r => r.Name).Select(Projection).ToListAsync(ct);

    public async Task<RoleDto> CreateAsync(CreateRoleRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Roles.AnyAsync(r => r.Name == request.Name, ct))
        {
            throw new ConflictException($"Role '{request.Name}' already exists.");
        }

        var permissions = await ResolvePermissionsAsync(request.Permissions, ct);
        var role = new Role { Name = request.Name, Description = request.Description, IsSystem = false };
        foreach (var p in permissions)
        {
            role.RolePermissions.Add(new RolePermission { PermissionId = p.Id });
        }

        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("role.create", "Role", role.Id, AuditOutcome.Success, new { role.Name, Permissions = permissions.Select(p => p.Code) }), ct);
        return await db.Roles.AsNoTracking().Where(r => r.Id == role.Id).Select(Projection).SingleAsync(ct);
    }

    public async Task<RoleDto> SetPermissionsAsync(Guid id, SetPermissionsRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var role = await db.Roles.Include(r => r.RolePermissions).SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Role", id);
        if (role.IsSystem)
        {
            throw new ConflictException("System roles cannot be modified.");
        }

        var permissions = await ResolvePermissionsAsync(request.Permissions, ct);
        role.RolePermissions.Clear();
        foreach (var p in permissions)
        {
            role.RolePermissions.Add(new RolePermission { RoleId = id, PermissionId = p.Id });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("role.set-permissions", "Role", id, AuditOutcome.Success, new { Permissions = permissions.Select(p => p.Code) }), ct);
        return await db.Roles.AsNoTracking().Where(r => r.Id == id).Select(Projection).SingleAsync(ct);
    }

    public async Task<IReadOnlyList<PermissionDto>> ListPermissionsAsync(CancellationToken ct) =>
        await db.Permissions.AsNoTracking().OrderBy(p => p.Code).Select(p => new PermissionDto(p.Code, p.Description)).ToListAsync(ct);

    private async Task<List<Permission>> ResolvePermissionsAsync(IReadOnlyList<string> codes, CancellationToken ct)
    {
        var distinct = codes.Distinct(StringComparer.Ordinal).ToList();
        var permissions = await db.Permissions.Where(p => distinct.Contains(p.Code)).ToListAsync(ct);
        var missing = distinct.Except(permissions.Select(p => p.Code), StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            throw new NotFoundException("Permission", string.Join(", ", missing));
        }

        return permissions;
    }

    private static readonly System.Linq.Expressions.Expression<Func<Role, RoleDto>> Projection = r =>
        new RoleDto(r.Id, r.Name, r.Description, r.IsSystem, r.RolePermissions.Select(rp => rp.Permission.Code).OrderBy(c => c).ToList(), r.UserRoles.Count);
}
