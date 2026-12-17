using EdgeAI.API.Authentication;
using EdgeAI.API.Filters;
using EdgeAI.Application.Common;
using EdgeAI.Application.Users;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

[ApiController]
[Route("api/users")]
[Produces("application/json")]
public sealed class UsersController(IUserService users) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.UsersRead)]
    [ProducesResponseType<PagedResult<UserDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<UserDto>>> List([FromQuery] UserListQuery query, CancellationToken ct) => Ok(await users.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.UsersRead)]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserDto>> Get(Guid id, CancellationToken ct) => Ok(await users.GetAsync(id, ct));

    [HttpPost]
    [RequirePermission(PermissionCodes.UsersManage)]
    [ProducesResponseType<CreatedUserDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CreatedUserDto>> Create([FromBody] CreateUserRequest request, CancellationToken ct)
    {
        var created = await users.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.User.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.UsersManage)]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserDto>> Update(Guid id, [FromBody] UpdateUserRequest request, CancellationToken ct) => Ok(await users.UpdateAsync(id, request, ct));

    [HttpPut("{id:guid}/roles")]
    [RequirePermission(PermissionCodes.UsersManage)]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserDto>> SetRoles(Guid id, [FromBody] SetRolesRequest request, CancellationToken ct) => Ok(await users.SetRolesAsync(id, request, ct));

    [HttpPost("{id:guid}/reset-password")]
    [RequirePermission(PermissionCodes.UsersManage)]
    [ProducesResponseType<ResetPasswordResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ResetPasswordResponse>> ResetPassword(Guid id, CancellationToken ct) => Ok(await users.ResetPasswordAsync(id, ct));
}

[ApiController]
[Route("api/roles")]
[Produces("application/json")]
public sealed class RolesController(IRoleService roles) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.UsersRead)]
    [ProducesResponseType<IReadOnlyList<RoleDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<RoleDto>>> List(CancellationToken ct) => Ok(await roles.ListAsync(ct));

    [HttpPost]
    [RequirePermission(PermissionCodes.RolesManage)]
    [ProducesResponseType<RoleDto>(StatusCodes.Status201Created)]
    public async Task<ActionResult<RoleDto>> Create([FromBody] CreateRoleRequest request, CancellationToken ct)
    {
        var role = await roles.CreateAsync(request, ct);
        return Created($"/api/roles/{role.Id}", role);
    }

    [HttpPut("{id:guid}/permissions")]
    [RequirePermission(PermissionCodes.RolesManage)]
    [ProducesResponseType<RoleDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RoleDto>> SetPermissions(Guid id, [FromBody] SetPermissionsRequest request, CancellationToken ct) => Ok(await roles.SetPermissionsAsync(id, request, ct));
}

[ApiController]
[Route("api/permissions")]
[Produces("application/json")]
public sealed class PermissionsController(IRoleService roles) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.UsersRead)]
    [ProducesResponseType<IReadOnlyList<PermissionDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PermissionDto>>> List(CancellationToken ct) => Ok(await roles.ListPermissionsAsync(ct));
}
