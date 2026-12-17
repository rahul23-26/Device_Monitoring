using EdgeAI.Domain.Common;

namespace EdgeAI.Domain.Entities;

public class User : Entity
{
    public required string Username { get; set; }
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public required string FullName { get; set; }
    public bool IsActive { get; set; } = true;
    public int FailedLoginCount { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }
    /// <summary>Null = platform user, sees every organisation.</summary>
    public Guid? OrganisationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<UserRole> UserRoles { get; } = [];
    public ICollection<RefreshToken> RefreshTokens { get; } = [];
    public Organisation? Organisation { get; set; }
}

public class Role : Entity
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    /// <summary>System roles are seeded and cannot be renamed, deleted or have their permissions changed.</summary>
    public bool IsSystem { get; set; }

    public ICollection<UserRole> UserRoles { get; } = [];
    public ICollection<RolePermission> RolePermissions { get; } = [];
}

public class Permission : Entity
{
    /// <summary>Dotted code such as <c>models.manage</c>; see PermissionCodes in EdgeAI.Shared.</summary>
    public required string Code { get; set; }
    public string? Description { get; set; }

    public ICollection<RolePermission> RolePermissions { get; } = [];
}

public class UserRole
{
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }

    public User User { get; set; } = null!;
    public Role Role { get; set; } = null!;
}

public class RolePermission
{
    public Guid RoleId { get; set; }
    public Guid PermissionId { get; set; }

    public Role Role { get; set; } = null!;
    public Permission Permission { get; set; } = null!;
}

/// <summary>Hashed, rotating refresh token. Reuse of a rotated token revokes the whole family.</summary>
public class RefreshToken : Entity
{
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedById { get; set; }
    public string? CreatedByIp { get; set; }

    public User User { get; set; } = null!;

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}
