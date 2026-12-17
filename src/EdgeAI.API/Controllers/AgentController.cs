using EdgeAI.API.Authentication;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Models;
using EdgeAI.Shared.Agent;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

/// <summary>Endpoints called by the edge agent. Every route needs a valid device client certificate (mTLS).</summary>
[ApiController]
[Route("api/agent")]
[AuthorizeDevice]
[Produces("application/json")]
public sealed class AgentController(IAgentService agent, ICommandMailbox mailbox, ICurrentActor actor) : ControllerBase
{
    private const int MaxWaitSeconds = 25;

    /// <summary>Identity echo, server time, configuration, expected model version and the trusted signing keys.</summary>
    [HttpGet("me")]
    [ProducesResponseType<AgentMeResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AgentMeResponse>> Me(CancellationToken ct) => Ok(await agent.GetMeAsync(ct));

    /// <summary>HTTP presence fallback when MQTT is unavailable.</summary>
    [HttpPost("heartbeat")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Heartbeat([FromBody] Heartbeat heartbeat, CancellationToken ct)
    {
        await agent.HeartbeatAsync(heartbeat, ct);
        return NoContent();
    }

    /// <summary>Commands for the calling device. Holds the request up to "wait" seconds until one arrives.</summary>
    [HttpGet("commands")]
    [ProducesResponseType<DeviceCommandBatch>(StatusCodes.Status200OK)]
    public async Task<ActionResult<DeviceCommandBatch>> Commands([FromQuery] int wait, CancellationToken ct)
    {
        await agent.PingAsync(ct);
        return Ok(new DeviceCommandBatch(await mailbox.ReceiveAsync(actor.DeviceId!.Value, TimeSpan.FromSeconds(Math.Clamp(wait, 0, MaxWaitSeconds)), ct)));
    }

    /// <summary>Connectivity probe used by the agent's buffer/reconnect logic.</summary>
    [HttpGet("ping")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Ping(CancellationToken ct)
    {
        await agent.PingAsync(ct);
        return NoContent();
    }

    /// <summary>Time-limited download link for a package the device has been commanded to install.</summary>
    [HttpGet("packages/{packageId:guid}/download")]
    [ProducesResponseType<DownloadLinkDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<DownloadLinkDto>> Download(Guid packageId, CancellationToken ct) =>
        Ok(await agent.GetPackageDownloadAsync(packageId, _ => new Uri(Url.ActionLink(nameof(DownloadContent), values: new { packageId })!), ct));

    [HttpGet("packages/{packageId:guid}/download/content")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> DownloadContent(Guid packageId, CancellationToken ct)
    {
        var package = await agent.OpenPackageAsync(packageId, ct);
        return File(package.Content, "application/zip", $"{packageId}.edgepkg");
    }

    /// <summary>HTTP fallback for deployment progress (normally published on MQTT).</summary>
    [HttpPost("deployments/{campaignId:guid}/progress")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Progress(Guid campaignId, [FromBody] DeploymentProgress progress, CancellationToken ct)
    {
        await agent.ReportProgressAsync(campaignId, progress, ct);
        return Accepted();
    }
}
