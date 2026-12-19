using EdgeAI.API.Authentication;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Training;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

/// <summary>
/// Automatic training: the datasets devices send, the trainings on devices and on the platform, and the models that wait for a person.
/// </summary>
[ApiController]
[Route("api/training")]
[Produces("application/json")]
public sealed class TrainingController(ITrainingService training) : ControllerBase
{
    /// <summary>Settings, every device's dataset, the groups of devices a shared model can serve, and the latest runs.</summary>
    [HttpGet("overview")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<TrainingOverviewDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TrainingOverviewDto>> Overview(CancellationToken ct) => Ok(await training.OverviewAsync(ct));

    [HttpGet("runs")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<PagedResult<TrainingRunDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<TrainingRunDto>>> Runs([FromQuery] TrainingRunListQuery query, CancellationToken ct) => Ok(await training.ListRunsAsync(query, ct));

    [HttpGet("runs/{id:guid}")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    [ProducesResponseType<TrainingRunDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TrainingRunDto>> Run(Guid id, CancellationToken ct) => Ok(await training.GetRunAsync(id, ct));

    /// <summary>Trains the shared model of a group now (platform users only). The model is tested and released, then waits for distribution.</summary>
    [HttpPost("shared/{groupKey}/train")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<SharedTrainingResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SharedTrainingResultDto>> TrainShared(string groupKey, CancellationToken ct) => Ok(await training.TrainSharedNowAsync(groupKey, ct));

    /// <summary>
    /// Prepares the rollout of a released model that waits for a person, to the devices it fits. The rollout follows the usual rules:
    /// approval by a second person when required, then Start on the deployment page.
    /// </summary>
    [HttpPost("runs/{id:guid}/distribute")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    [ProducesResponseType<CampaignDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<CampaignDto>> Distribute(Guid id, CancellationToken ct) => Ok(await training.DistributeAsync(id, ct));
}
