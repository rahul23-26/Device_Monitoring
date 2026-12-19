using EdgeAI.API.Authentication;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Training;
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

    /// <summary>
    /// Desired state, pulled by the agent every Agent:TargetPollSeconds: the deploy command that brings the calling device to the
    /// model it should run, or 204 when there is nothing to do. A device that missed its campaign's command (offline past the grace
    /// period, a lost message) gets the version here once it is back. So does a device that says it runs no model
    /// (<c>?running=none</c>) although its last rollout succeeded: it was set up again or lost its storage.
    /// </summary>
    [HttpGet("target")]
    [ProducesResponseType<DeviceCommand>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Target([FromQuery] string? running, CancellationToken ct)
    {
        var runsNoModel = string.Equals(running, TargetQuery.NoModel, StringComparison.OrdinalIgnoreCase);
        var command = await agent.GetTargetAsync(packageId => new Uri(Url.ActionLink(nameof(DownloadContent), values: new { packageId })!), runsNoModel, ct);
        return command is null ? NoContent() : Ok(command);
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

    /// <summary>
    /// The package bytes. Honours HTTP Range requests (206 Partial Content), so an agent fetches a large package in pieces
    /// and continues after a broken connection instead of starting again; a request without Range gets the whole file.
    /// </summary>
    [HttpGet("packages/{packageId:guid}/download/content")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    public async Task<IActionResult> DownloadContent(Guid packageId, CancellationToken ct)
    {
        var package = await agent.OpenPackageAsync(packageId, ct);
        return File(package.Content, "application/zip", $"{packageId}.edgepkg", enableRangeProcessing: true);
    }

    /// <summary>
    /// Problems the device saw: failures of the agent, errors from the operating system's log, resources running out, and what the
    /// agent repaired by itself. They appear in the Error Center; one open error per device and code, repeats counted.
    /// </summary>
    [HttpPost("errors")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Errors([FromBody] AgentErrorBatch batch, CancellationToken ct)
    {
        await agent.ReportErrorsAsync(batch, ct);
        return NoContent();
    }

    /// <summary>
    /// Readings the agent recorded for automatic training (one every 10 seconds by default). Stored per device and feature set; a
    /// re-sent batch adds nothing. Answers how many readings were new.
    /// </summary>
    [HttpPost("training/readings")]
    [RequestSizeLimit(4 * 1024 * 1024)]
    [ProducesResponseType<TrainingReadingsAck>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TrainingReadingsAck>> TrainingReadings([FromBody] AgentReadingBatch batch, [FromServices] ITrainingIngestService training, CancellationToken ct) =>
        Ok(new TrainingReadingsAck(await training.AddReadingsAsync(batch, ct)));

    /// <summary>
    /// What an automatic training on the device found. A model that passed its test and beats the one in use is attached; the platform
    /// registers, signs, tests and releases it, then rolls it out to this device. Answers the run's status on the platform.
    /// </summary>
    [HttpPost("training/runs")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    [ProducesResponseType<TrainingRunAck>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TrainingRunAck>> TrainingRun([FromBody] AgentTrainingRun run, [FromServices] ITrainingIngestService training, CancellationToken ct) =>
        Ok(new TrainingRunAck((await training.ReportRunAsync(run, ct)).ToString()));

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
