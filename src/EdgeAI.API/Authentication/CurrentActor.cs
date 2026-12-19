using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;

namespace EdgeAI.API.Authentication;

/// <summary>
/// Resolves the acting principal from the HTTP context: user JWT claims or the device certificate identity. A background job may set
/// <see cref="ActorOverride"/> in its scope to act as a named account; outside a request and without one it is the system.
/// </summary>
public sealed class CurrentActor(IHttpContextAccessor accessor, ActorOverride actorOverride) : ICurrentActor
{
    public const string DeviceIdClaim = "device_id";

    private HttpContext? Http => accessor.HttpContext;

    private ICurrentActor? Override => actorOverride.Actor;

    public ActorType ActorType => Override?.ActorType ?? (DeviceId is not null ? ActorType.Device : UserId is not null ? ActorType.User : ActorType.System);

    public Guid? UserId => Override is { } o ? o.UserId : Guid.TryParse(Http?.User.FindFirst(ClaimNames.Subject)?.Value, out var id) && Http?.User.FindFirst(ClaimNames.TokenType)?.Value == ClaimNames.UserTokenType ? id : null;

    public Guid? DeviceId => Override is { } o ? o.DeviceId : Guid.TryParse(Http?.User.FindFirst(DeviceIdClaim)?.Value, out var id) ? id : null;

    public Guid? OrganisationId => Override is { } o ? o.OrganisationId : UserId is not null && Guid.TryParse(Http?.User.FindFirst(ClaimNames.Organisation)?.Value, out var id) ? id : null;

    public string? Name => Override is { } o ? o.Name : Http?.User.FindFirst(ClaimNames.Username)?.Value ?? Http?.User.Identity?.Name;

    public string? IpAddress => Override is { } o ? o.IpAddress : Http?.Connection.RemoteIpAddress?.ToString();

    public string? UserAgent => Override is { } o ? o.UserAgent : Http?.Request.Headers.UserAgent.ToString();

    public string? RequestId => Override is { } o ? o.RequestId : Http?.TraceIdentifier;

    public bool HasPermission(string permissionCode) => Override is { } o ? o.HasPermission(permissionCode) : Http?.User.HasClaim(ClaimNames.Permission, permissionCode) == true;
}
