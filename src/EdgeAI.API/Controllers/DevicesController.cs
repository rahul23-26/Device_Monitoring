using EdgeAI.API.Authentication;
using EdgeAI.API.Filters;
using EdgeAI.Application.Common;
using EdgeAI.Application.Devices;
using EdgeAI.Shared.Agent;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EdgeAI.API.Controllers;

[ApiController]
[Route("api/devices")]
[Produces("application/json")]
public sealed class DevicesController(IDeviceService devices, IEnrollmentTokenService tokens, IEnrollmentService enrollment, IDeviceCertificateService certificates) : ControllerBase
{
    // ------------------------------------------------------------ enrollment tokens

    [HttpPost("enrollment-tokens")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<EnrollmentTokenCreatedDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EnrollmentTokenCreatedDto>> CreateEnrollmentToken([FromBody] CreateEnrollmentTokenRequest request, CancellationToken ct)
    {
        var created = await tokens.CreateAsync(request, ct);
        return Created($"/api/devices/enrollment-tokens/{created.Id}", created);
    }

    [HttpGet("enrollment-tokens")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<PagedResult<EnrollmentTokenDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<EnrollmentTokenDto>>> ListEnrollmentTokens([FromQuery] EnrollmentTokenListQuery query, CancellationToken ct) => Ok(await tokens.ListAsync(query, ct));

    [HttpDelete("enrollment-tokens/{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RevokeEnrollmentToken(Guid id, CancellationToken ct)
    {
        await tokens.RevokeAsync(id, ct);
        return NoContent();
    }

    // ------------------------------------------------------------ registration (agent, anonymous + token)

    /// <summary>Registers a device with a one-time enrollment token and a CSR. Returns its certificate, the CA chain, endpoints, trusted signing keys and configuration.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Enrollment)]
    [ProducesResponseType<RegisterDeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<RegisterDeviceResponse>> Register([FromBody] RegisterDeviceRequest request, CancellationToken ct) =>
        Ok(await enrollment.RegisterAsync(request, new Uri($"{Request.Scheme}://{Request.Host}"), ct));

    // ------------------------------------------------------------ inventory

    [HttpGet]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<PagedResult<DeviceSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<DeviceSummaryDto>>> List([FromQuery] DeviceListQuery query, CancellationToken ct) => Ok(await devices.ListAsync(query, ct));

    /// <summary>
    /// Creates a device as Registered and returns its one-time registration key, usable only by this device code. The
    /// device becomes Provisioning when its agent registers with the key and Online with its first heartbeat. Repeating
    /// it for a device that never connected, or one that was decommissioned, hands out a new key and voids the old one.
    /// </summary>
    [HttpPost]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceRegistrationDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DeviceRegistrationDto>> Create([FromBody] CreateDeviceRequest request, CancellationToken ct)
    {
        var created = await devices.CreateAsync(request, ct);
        return Created($"/api/devices/{created.Device.Id}", created);
    }

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<DeviceDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DeviceDetailDto>> Get(Guid id, CancellationToken ct) => Ok(await devices.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceDetailDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceDetailDto>> Update(Guid id, [FromBody] UpdateDeviceRequest request, CancellationToken ct) => Ok(await devices.UpdateAsync(id, request, ct));

    /// <summary>Decommissions the device: revokes its certificates, takes it out of its groups and keeps it with its history (list it with status=Decommissioned).</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Decommission(Guid id, CancellationToken ct)
    {
        await devices.DecommissionAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/health")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<DeviceHealthDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceHealthDto>> Health(Guid id, CancellationToken ct) => Ok(await devices.GetHealthAsync(id, ct));

    /// <summary>Stores the agent configuration and pushes a Config command to the device over the command channel.</summary>
    [HttpPut("{id:guid}/configuration")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceConfigurationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DeviceConfigurationResultDto>> SetConfiguration(Guid id, [FromBody] AgentConfiguration configuration, CancellationToken ct) =>
        Ok(await devices.SetConfigurationAsync(id, configuration, ct));

    /// <summary>Puts the device into Maintenance (excluded from new campaigns) or clears it.</summary>
    [HttpPut("{id:guid}/status")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<DeviceDetailDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceDetailDto>> SetStatus(Guid id, [FromBody] SetDeviceStatusRequest request, CancellationToken ct) => Ok(await devices.SetStatusAsync(id, request, ct));

    [HttpGet("{id:guid}/deployments")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<DeviceDeploymentDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceDeploymentDto>>> Deployments(Guid id, CancellationToken ct) => Ok(await devices.ListDeploymentsAsync(id, ct));

    // ------------------------------------------------------------ certificates

    [HttpGet("{id:guid}/certificates")]
    [RequirePermission(PermissionCodes.DevicesRead)]
    [ProducesResponseType<IReadOnlyList<DeviceCertificateDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceCertificateDto>>> Certificates(Guid id, CancellationToken ct) => Ok(await certificates.ListAsync(id, ct));

    /// <summary>Revokes every active certificate; the device loses access immediately and must re-enrol with a new token.</summary>
    [HttpPost("{id:guid}/certificates/revoke")]
    [RequirePermission(PermissionCodes.DevicesManage)]
    [ProducesResponseType<IReadOnlyList<DeviceCertificateDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceCertificateDto>>> RevokeCertificates(Guid id, [FromBody] RevokeCertificateRequest request, CancellationToken ct) =>
        Ok(await certificates.RevokeActiveAsync(id, request.Reason, ct));

    /// <summary>Agent-initiated renewal over mTLS with a fresh CSR. The previous certificate stays valid until it expires.</summary>
    [HttpPost("{id:guid}/certificates/renew")]
    [AuthorizeDevice]
    [ProducesResponseType<RenewedCertificateDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<RenewedCertificateDto>> RenewCertificate(Guid id, [FromBody] RenewCertificateRequest request, CancellationToken ct) =>
        Ok(await certificates.RenewAsync(id, request.CsrPem, ct));
}
