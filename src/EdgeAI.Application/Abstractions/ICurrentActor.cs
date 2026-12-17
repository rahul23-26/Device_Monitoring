using EdgeAI.Domain.Enums;

namespace EdgeAI.Application.Abstractions;

/// <summary>Who is performing the current operation: a console user (JWT), a device (mTLS) or the system (workers).</summary>
public interface ICurrentActor
{
    ActorType ActorType { get; }
    Guid? UserId { get; }
    Guid? DeviceId { get; }
    /// <summary>Organisation of the signed-in user; null for platform users, devices and workers.</summary>
    Guid? OrganisationId { get; }
    string? Name { get; }
    string? IpAddress { get; }
    string? UserAgent { get; }
    string? RequestId { get; }
    bool HasPermission(string permissionCode);

    /// <summary>User id for operations that require an authenticated user; throws otherwise.</summary>
    Guid RequiredUserId => UserId ?? throw new Common.UnauthorizedException("An authenticated user is required.");
}

/// <summary>Actor used by background services.</summary>
public sealed class SystemActor : ICurrentActor
{
    public static readonly SystemActor Instance = new();
    public ActorType ActorType => ActorType.System;
    public Guid? UserId => null;
    public Guid? DeviceId => null;
    public Guid? OrganisationId => null;
    public string? Name => "system";
    public string? IpAddress => null;
    public string? UserAgent => null;
    public string? RequestId => null;
    public bool HasPermission(string permissionCode) => true;
}
