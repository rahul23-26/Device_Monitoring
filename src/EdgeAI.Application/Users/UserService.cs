using System.Security.Cryptography;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Users;

public interface IUserService
{
    Task<PagedResult<UserDto>> ListAsync(UserListQuery query, CancellationToken ct);
    Task<UserDto> GetAsync(Guid id, CancellationToken ct);
    Task<CreatedUserDto> CreateAsync(CreateUserRequest request, CancellationToken ct);
    Task<UserDto> UpdateAsync(Guid id, UpdateUserRequest request, CancellationToken ct);
    Task<UserDto> SetRolesAsync(Guid id, SetRolesRequest request, CancellationToken ct);
    Task<ResetPasswordResponse> ResetPasswordAsync(Guid id, CancellationToken ct);
}

public sealed class UserService(IEdgeAiDbContext db, IPasswordHasher hasher, IAuditWriter audit, ICurrentActor actor, TimeProvider clock) : IUserService
{
    private static readonly IReadOnlyDictionary<string, System.Linq.Expressions.Expression<Func<User, object>>> Sortable =
        new Dictionary<string, System.Linq.Expressions.Expression<Func<User, object>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["username"] = u => u.Username,
            ["email"] = u => u.Email,
            ["fullName"] = u => u.FullName,
            ["createdAt"] = u => u.CreatedAt,
            ["lastLoginAt"] = u => u.LastLoginAt!,
        };

    public async Task<PagedResult<UserDto>> ListAsync(UserListQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.Users.AsNoTracking();
        if (query.IsActive is { } active) q = q.Where(u => u.IsActive == active);
        if (!string.IsNullOrWhiteSpace(query.Role)) q = q.Where(u => u.UserRoles.Any(ur => ur.Role.Name == query.Role));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.ToUpperInvariant();
            q = q.Where(u => u.Username.ToUpper().Contains(s) || u.Email.ToUpper().Contains(s) || u.FullName.ToUpper().Contains(s));
        }

        return await q.ApplySort(query, Sortable, x => x.OrderBy(u => u.Username)).Select(Projection).ToPagedResultAsync(query, ct);
    }

    public async Task<UserDto> GetAsync(Guid id, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == id).Select(Projection).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("User", id);

    public async Task<CreatedUserDto> CreateAsync(CreateUserRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Across all organisations: names and addresses are unique on the platform.
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Username == request.Username || u.Email == request.Email, ct))
        {
            throw new ConflictException("A user with the same username or email already exists.");
        }

        // A user of an organisation can only create colleagues.
        var organisationId = actor.OrganisationId ?? request.OrganisationId;
        if (organisationId is { } wanted && !await db.Organisations.AnyAsync(o => o.Id == wanted, ct))
        {
            throw new NotFoundException("Organisation", wanted);
        }

        var roles = await ResolveRolesAsync(request.Roles, ct);
        var password = request.Password ?? GenerateTemporaryPassword();
        var now = clock.GetUtcNow();
        var user = new User
        {
            Username = request.Username,
            Email = request.Email,
            FullName = request.FullName,
            PasswordHash = hasher.Hash(password),
            OrganisationId = organisationId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        foreach (var role in roles)
        {
            user.UserRoles.Add(new UserRole { RoleId = role.Id, AssignedAt = now });
        }

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("user.create", "User", user.Id, AuditOutcome.Success, new { user.Username, Roles = roles.Select(r => r.Name) }), ct);
        return new CreatedUserDto(await GetAsync(user.Id, ct), password);
    }

    public async Task<UserDto> UpdateAsync(Guid id, UpdateUserRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Id != id && u.Email == request.Email, ct))
        {
            throw new ConflictException("Another user already uses this email.");
        }

        if (!request.IsActive && id == actor.UserId)
        {
            throw new ConflictException("You cannot deactivate your own account.");
        }

        var now = clock.GetUtcNow();
        user.Email = request.Email;
        user.FullName = request.FullName;
        user.IsActive = request.IsActive;
        user.UpdatedAt = now;
        if (!request.IsActive)
        {
            await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("user.update", "User", id, AuditOutcome.Success, request), ct);
        return await GetAsync(id, ct);
    }

    public async Task<UserDto> SetRolesAsync(Guid id, SetRolesRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await db.Users.Include(u => u.UserRoles).SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        var roles = await ResolveRolesAsync(request.Roles, ct);
        var now = clock.GetUtcNow();
        user.UserRoles.Clear();
        foreach (var role in roles)
        {
            user.UserRoles.Add(new UserRole { UserId = id, RoleId = role.Id, AssignedAt = now });
        }

        user.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("user.set-roles", "User", id, AuditOutcome.Success, new { Roles = roles.Select(r => r.Name) }), ct);
        return await GetAsync(id, ct);
    }

    public async Task<ResetPasswordResponse> ResetPasswordAsync(Guid id, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User", id);
        var now = clock.GetUtcNow();
        var password = GenerateTemporaryPassword();
        user.PasswordHash = hasher.Hash(password);
        user.FailedLoginCount = 0;
        user.LockedUntil = null;
        user.UpdatedAt = now;
        await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("user.reset-password", "User", id, AuditOutcome.Success, null), ct);
        return new ResetPasswordResponse(password);
    }

    private async Task<List<Role>> ResolveRolesAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        var distinct = names.Distinct(StringComparer.Ordinal).ToList();
        var roles = await db.Roles.Where(r => distinct.Contains(r.Name)).ToListAsync(ct);
        var missing = distinct.Except(roles.Select(r => r.Name), StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            throw new NotFoundException("Role", string.Join(", ", missing));
        }

        return roles;
    }

    /// <summary>16 chars from an unambiguous alphabet, guaranteed to satisfy the password policy.</summary>
    internal static string GenerateTemporaryPassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string all = upper + lower + digits;
        Span<char> chars = stackalloc char[16];
        chars[0] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        chars[1] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        chars[2] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        for (var i = 3; i < chars.Length; i++)
        {
            chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
        }

        RandomNumberGenerator.Shuffle(chars);
        return new string(chars);
    }

    private static readonly System.Linq.Expressions.Expression<Func<User, UserDto>> Projection = u =>
        new UserDto(u.Id, u.Username, u.Email, u.FullName, u.IsActive, u.LockedUntil, u.LastLoginAt, u.CreatedAt, u.UserRoles.Select(ur => ur.Role.Name).OrderBy(n => n).ToList(),
            u.OrganisationId, u.Organisation == null ? null : u.Organisation.Name);
}
