using EdgeAI.API.Authentication;
using EdgeAI.Application.Devices;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

[ApiController]
[Route("api/device-groups")]
[Produces("application/json")]
public sealed class DeviceGroupsController(IDeviceGroupService groups) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<DeviceGroupDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceGroupDto>>> List(CancellationToken ct) => Ok(await groups.ListAsync(ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<DeviceGroupDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeviceGroupDto>> Get(Guid id, CancellationToken ct) => Ok(await groups.GetAsync(id, ct));

    [HttpPost]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceGroupDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DeviceGroupDto>> Create([FromBody] CreateDeviceGroupRequest request, CancellationToken ct)
    {
        var created = await groups.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceGroupDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceGroupDto>> Update(Guid id, [FromBody] UpdateDeviceGroupRequest request, CancellationToken ct) => Ok(await groups.UpdateAsync(id, request, ct));

    /// <summary>Deletes the group. Refused (409) while an active campaign references it.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await groups.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/devices")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceGroupDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeviceGroupDto>> AddDevices(Guid id, [FromBody] AddGroupDevicesRequest request, CancellationToken ct) => Ok(await groups.AddDevicesAsync(id, request, ct));

    [HttpDelete("{id:guid}/devices/{deviceId:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceGroupDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceGroupDto>> RemoveDevice(Guid id, Guid deviceId, CancellationToken ct) => Ok(await groups.RemoveDeviceAsync(id, deviceId, ct));
}

[ApiController]
[Route("api/device-classes")]
[Produces("application/json")]
public sealed class DeviceClassesController(IDeviceClassService classes) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<DeviceClassDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceClassDto>>> List(CancellationToken ct) => Ok(await classes.ListAsync(ct));
}
