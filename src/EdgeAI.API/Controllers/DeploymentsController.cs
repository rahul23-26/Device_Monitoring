using System.Text.Json;
using EdgeAI.API.Authentication;
using EdgeAI.Application.Common;
using EdgeAI.Application.Deployments;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Mvc;

namespace EdgeAI.API.Controllers;

[ApiController]
[Route("api/deployments")]
[Produces("application/json")]
public sealed class DeploymentsController(ICampaignService campaigns, ICampaignEventBus events) : ControllerBase
{
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    [HttpPost]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    [ProducesResponseType<CampaignDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<CampaignDto>> Create([FromBody] CreateCampaignRequest request, CancellationToken ct)
    {
        var created = await campaigns.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpGet]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<PagedResult<CampaignDto>>> List([FromQuery] CampaignListQuery query, CancellationToken ct) => Ok(await campaigns.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    [ProducesResponseType<CampaignDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CampaignDto>> Get(Guid id, CancellationToken ct) => Ok(await campaigns.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    public async Task<ActionResult<CampaignDto>> Update(Guid id, [FromBody] UpdateCampaignRequest request, CancellationToken ct) => Ok(await campaigns.UpdateAsync(id, request, ct));

    /// <summary>Dry-run compatibility report with the reason per device.</summary>
    [HttpPost("{id:guid}/validate")]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<ValidationReportDto>> Validate(Guid id, CancellationToken ct) => Ok(await campaigns.ValidateAsync(id, ct));

    [HttpPost("{id:guid}/start")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    [ProducesResponseType<CampaignDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CampaignDto>> Start(Guid id, CancellationToken ct) => Ok(await campaigns.StartAsync(id, ct));

    [HttpPost("{id:guid}/promote")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    public async Task<ActionResult<CampaignDto>> Promote(Guid id, CancellationToken ct) => Ok(await campaigns.PromoteAsync(id, ct));

    [HttpPost("{id:guid}/pause")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    public async Task<ActionResult<CampaignDto>> Pause(Guid id, CancellationToken ct) => Ok(await campaigns.PauseAsync(id, ct));

    [HttpPost("{id:guid}/resume")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    public async Task<ActionResult<CampaignDto>> Resume(Guid id, CancellationToken ct) => Ok(await campaigns.ResumeAsync(id, ct));

    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    public async Task<ActionResult<CampaignDto>> Cancel(Guid id, CancellationToken ct) => Ok(await campaigns.CancelAsync(id, ct));

    [HttpPost("{id:guid}/rollback")]
    [RequirePermission(PermissionCodes.DeploymentsRollback)]
    public async Task<ActionResult<CampaignDto>> Rollback(Guid id, [FromBody] RollbackRequest request, CancellationToken ct) => Ok(await campaigns.RollbackAsync(id, request, ct));

    [HttpGet("{id:guid}/targets")]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<PagedResult<TargetDto>>> Targets(Guid id, [FromQuery] TargetListQuery query, CancellationToken ct) => Ok(await campaigns.ListTargetsAsync(id, query, ct));

    [HttpPost("{id:guid}/targets/{targetId:guid}/retry")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    public async Task<ActionResult<TargetDto>> Retry(Guid id, Guid targetId, CancellationToken ct) => Ok(await campaigns.RetryTargetAsync(id, targetId, ct));

    [HttpGet("{id:guid}/history")]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<IReadOnlyList<HistoryEntryDto>>> History(Guid id, CancellationToken ct) => Ok(await campaigns.HistoryAsync(id, ct));

    /// <summary>Server-sent events: a snapshot first, then campaign, target, health and rollback changes as they happen.</summary>
    [HttpGet("{id:guid}/stream")]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    [Produces("text/event-stream")]
    public async Task Stream(Guid id, CancellationToken ct)
    {
        // Subscribe before reading the snapshot so no change falls between the two.
        using var subscription = events.Subscribe(id);
        var snapshot = await campaigns.GetAsync(id, ct);
        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        try
        {
            await WriteEventAsync("snapshot", snapshot, ct);
            var pending = subscription.Reader.WaitToReadAsync(ct).AsTask();
            while (true)
            {
                if (await Task.WhenAny(pending, Task.Delay(KeepAlive, ct)) != pending)
                {
                    ct.ThrowIfCancellationRequested();
                    await Response.WriteAsync(": keep-alive\n\n", ct);
                    await Response.Body.FlushAsync(ct);
                    continue;
                }

                if (!await pending)
                {
                    return;
                }

                while (subscription.Reader.TryRead(out var item))
                {
                    await WriteEventAsync(item.Type, item, ct);
                }

                pending = subscription.Reader.WaitToReadAsync(ct).AsTask();
            }
        }
        catch (OperationCanceledException)
        {
            // client disconnected
        }
    }

    private async Task WriteEventAsync(string type, object data, CancellationToken ct)
    {
        await Response.WriteAsync($"event: {type}\ndata: {JsonSerializer.Serialize(data, JsonDefaults.Options)}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }
}

[ApiController]
[Route("api/rollbacks")]
[Produces("application/json")]
public sealed class RollbacksController(IRollbackQueryService rollbacks) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<PagedResult<RollbackRecordDto>>> List([FromQuery] RollbackListQuery query, CancellationToken ct) => Ok(await rollbacks.ListAsync(query, ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<RollbackDetailDto>> Get(Guid id, CancellationToken ct) => Ok(await rollbacks.GetAsync(id, ct));
}
