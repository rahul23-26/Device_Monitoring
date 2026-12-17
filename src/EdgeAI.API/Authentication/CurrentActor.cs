using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;

namespace EdgeAI.API.Authentication;

/// <summary>Resolves the acting principal from the HTTP context: user JWT claims now, device certificate identity in Phase 6.</summary>
public sealed class CurrentActor(IHttpContextAccessor accessor) : ICurrentActor
{
    public const string DeviceIdClaim = "device_id";

    private HttpContext? Http => accessor.HttpContext;

    public ActorType ActorType => DeviceId is not null ? ActorType.Device : UserId is not null ? ActorType.User : ActorType.System;

    public Guid? UserId => Guid.TryParse(Http?.User.FindFirst(ClaimNames.Subject)?.Value, out var id) && Http?.User.FindFirst(ClaimNames.TokenType)?.Value == ClaimNames.UserTokenType ? id : null;

    public Guid? DeviceId => Guid.TryParse(Http?.User.FindFirst(DeviceIdClaim)?.Value, out var id) ? id : null;

    public Guid? OrganisationId => UserId is not null && Guid.TryParse(Http?.User.FindFirst(ClaimNames.Organisation)?.Value, out var id) ? id : null;

    public string? Name => Http?.User.FindFirst(ClaimNames.Username)?.Value ?? Http?.User.Identity?.Name;

    public string? IpAddress => Http?.Connection.RemoteIpAddress?.ToString();

    public string? UserAgent => Http?.Request.Headers.UserAgent.ToString();

    public string? RequestId => Http?.TraceIdentifier;

    public bool HasPermission(string permissionCode) => Http?.User.HasClaim(ClaimNames.Permission, permissionCode) == true;
}
