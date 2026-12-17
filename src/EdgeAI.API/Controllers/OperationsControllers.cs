using EdgeAI.API.Authentication;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.Notifications;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

[ApiController]
[Route("api/audit-logs")]
[Produces("application/json")]
public sealed class AuditLogsController(IAuditQueryService audit) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.AuditRead)]
    [ProducesResponseType<PagedResult<AuditLogDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<AuditLogDto>>> List([FromQuery] AuditListQuery query, CancellationToken ct) => Ok(await audit.ListAsync(query, ct));

    [HttpGet("{id:long}")]
    [RequirePermission(PermissionCodes.AuditRead)]
    [ProducesResponseType<AuditLogDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AuditLogDto>> Get(long id, CancellationToken ct) => Ok(await audit.GetAsync(id, ct));
}

[ApiController]
[Route("api/system/configurations")]
[Produces("application/json")]
public sealed class SystemConfigurationsController(ISystemConfigurationService config) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<IReadOnlyList<SystemConfigurationDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SystemConfigurationDto>>> List(CancellationToken ct) => Ok(await config.ListAsync(ct));

    [HttpPut("{key}")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<SystemConfigurationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SystemConfigurationDto>> Update(string key, [FromBody] UpdateConfigurationRequest request, CancellationToken ct) => Ok(await config.UpdateAsync(key, request, ct));
}

[ApiController]
[Route("api/notifications")]
[Produces("application/json")]
[Authorize(AuthenticationSchemes = AuthSchemes.UserJwt)]
public sealed class NotificationsController(INotificationService notifications) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<PagedResult<NotificationDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<NotificationDto>>> List([FromQuery] NotificationListQuery query, CancellationToken ct) => Ok(await notifications.ListAsync(query, ct));

    [HttpGet("unread-count")]
    [ProducesResponseType<int>(StatusCodes.Status200OK)]
    public async Task<ActionResult<int>> UnreadCount(CancellationToken ct) => Ok(await notifications.UnreadCountAsync(ct));

    [HttpPut("{id:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
    {
        await notifications.MarkReadAsync(id, ct);
        return NoContent();
    }

    [HttpPut("read-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(ct);
        return NoContent();
    }
}
