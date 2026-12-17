using System.Text;
using EdgeAI.API.Authentication;
using EdgeAI.Application.Approvals;
using EdgeAI.Application.Common;
using EdgeAI.Application.Connectors;
using EdgeAI.Application.Documents;
using EdgeAI.Application.Evaluations;
using EdgeAI.Application.Organisations;
using EdgeAI.Application.Reports;
using EdgeAI.Application.Reviews;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EdgeAI.API.Controllers;

/// <summary>Answers 404 while the feature flag is off, as if the module were not installed.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireFeatureAttribute(string key) : Attribute, IAsyncActionFilter
{
    public string Key { get; } = key;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var config = context.HttpContext.RequestServices.GetRequiredService<ISystemConfigReader>();
        if (!await config.GetBoolAsync(Key, true, context.HttpContext.RequestAborted))
        {
            throw new NotFoundException($"This function is switched off ({Key}).");
        }

        await next();
    }
}

[ApiController]
[Route("api/approvals")]
[Produces("application/json")]
public sealed class ApprovalsController(IApprovalService approvals) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<PagedResult<ApprovalDto>>> List([FromQuery] ApprovalListQuery query, CancellationToken ct) => Ok(await approvals.ListAsync(query, ct));

    /// <summary>Asks for approval of a prepared rollout. Changing the rollout later withdraws the request.</summary>
    [HttpPost("deployments/{campaignId:guid}")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApprovalDto>> Submit(Guid campaignId, [FromBody] SubmitApprovalRequest request, CancellationToken ct) => Ok(await approvals.SubmitCampaignAsync(campaignId, request, ct));

    [HttpPost("{id:guid}/approve")]
    [RequirePermission(PermissionCodes.DeploymentsApprove)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ApprovalDto>> Approve(Guid id, [FromBody] ApprovalDecisionRequest request, CancellationToken ct) => Ok(await approvals.DecideAsync(id, approve: true, request, ct));

    [HttpPost("{id:guid}/reject")]
    [RequirePermission(PermissionCodes.DeploymentsApprove)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApprovalDto>> Reject(Guid id, [FromBody] ApprovalDecisionRequest request, CancellationToken ct) => Ok(await approvals.DecideAsync(id, approve: false, request, ct));

    [HttpPost("{id:guid}/withdraw")]
    [RequirePermission(PermissionCodes.DeploymentsManage)]
    public async Task<ActionResult<ApprovalDto>> Withdraw(Guid id, CancellationToken ct) => Ok(await approvals.WithdrawAsync(id, ct));
}

[ApiController]
[Route("api/organisations")]
[Produces("application/json")]
public sealed class OrganisationsController(IOrganisationService organisations) : ControllerBase
{
    /// <summary>All organisations for platform users; the own one for users of an organisation.</summary>
    [HttpGet]
    [RequirePermission(PermissionCodes.UsersRead)]
    public async Task<ActionResult<IReadOnlyList<OrganisationDto>>> List(CancellationToken ct) => Ok(await organisations.ListAsync(ct));

    [HttpPost]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrganisationDto>> Create([FromBody] CreateOrganisationRequest request, CancellationToken ct) => Ok(await organisations.CreateAsync(request, ct));

    /// <summary>Renames or suspends. Users of a suspended organisation cannot sign in.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<ActionResult<OrganisationDto>> Update(Guid id, [FromBody] UpdateOrganisationRequest request, CancellationToken ct) => Ok(await organisations.UpdateAsync(id, request, ct));

    /// <summary>Moves device groups and the devices in them to the organisation.</summary>
    [HttpPost("{id:guid}/device-groups")]
    [RequirePermission(PermissionCodes.SystemManage)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrganisationDto>> AssignGroups(Guid id, [FromBody] AssignGroupsRequest request, CancellationToken ct) => Ok(await organisations.AssignGroupsAsync(id, request, ct));
}

[ApiController]
[Route("api/reviews")]
[Produces("application/json")]
[RequireFeature(SystemConfigKeys.FeatureAnomalyReview)]
public sealed class ReviewsController(IAnomalyReviewService reviews) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<PagedResult<AnomalyReviewDto>>> List([FromQuery] ReviewListQuery query, CancellationToken ct) => Ok(await reviews.ListAsync(query, ct));

    /// <summary>How often people agreed with each model version.</summary>
    [HttpGet("quality")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<IReadOnlyList<ReviewQualityDto>>> Quality(CancellationToken ct) => Ok(await reviews.QualityAsync(ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.ReviewsManage)]
    public async Task<ActionResult<AnomalyReviewDto>> Decide(Guid id, [FromBody] ReviewDecisionRequest request, CancellationToken ct) => Ok(await reviews.DecideAsync(id, request, ct));
}

[ApiController]
[Route("api/models/{modelId:guid}")]
[Produces("application/json")]
[RequireFeature(SystemConfigKeys.FeatureModelEvaluation)]
public sealed class EvaluationsController(IEvaluationService evaluations) : ControllerBase
{
    /// <summary>Newest evaluation of each version, side by side.</summary>
    [HttpGet("evaluations")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    public async Task<ActionResult<IReadOnlyList<EvaluationDto>>> Compare(Guid modelId, CancellationToken ct) => Ok(await evaluations.CompareAsync(modelId, ct));

    [HttpGet("versions/{versionId:guid}/evaluations")]
    [RequirePermission(PermissionCodes.ModelsRead)]
    public async Task<ActionResult<IReadOnlyList<EvaluationDto>>> History(Guid modelId, Guid versionId, CancellationToken ct) => Ok(await evaluations.HistoryAsync(modelId, versionId, ct));

    /// <summary>Runs the model on generated normal and abnormal samples and checks quality, false alarms and speed.</summary>
    [HttpPost("versions/{versionId:guid}/evaluate")]
    [RequirePermission(PermissionCodes.ModelsManage)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<EvaluationDto>> Run(Guid modelId, Guid versionId, [FromQuery] double? threshold, CancellationToken ct) => Ok(await evaluations.RunAsync(modelId, versionId, ct, threshold));
}

[ApiController]
[Route("api/connectors/webhooks")]
[Produces("application/json")]
[RequireFeature(SystemConfigKeys.FeatureWebhooks)]
public sealed class WebhooksController(IWebhookService webhooks) : ControllerBase
{
    [HttpGet]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<ActionResult<IReadOnlyList<WebhookConnectorDto>>> List(CancellationToken ct) => Ok(await webhooks.ListAsync(ct));

    [HttpPost]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<ActionResult<WebhookConnectorDto>> Create([FromBody] SaveWebhookConnectorRequest request, CancellationToken ct) => Ok(await webhooks.CreateAsync(request, ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<ActionResult<WebhookConnectorDto>> Update(Guid id, [FromBody] SaveWebhookConnectorRequest request, CancellationToken ct) => Ok(await webhooks.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await webhooks.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>The key the receiver needs to check the signature. Every display is recorded in the audit trail.</summary>
    [HttpGet("{id:guid}/secret")]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<ActionResult<WebhookSecretDto>> Secret(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await webhooks.GetSecretAsync(id, ct));
    }

    [HttpPost("{id:guid}/test")]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<IActionResult> Test(Guid id, CancellationToken ct)
    {
        await webhooks.TestAsync(id, ct);
        return Accepted();
    }

    [HttpGet("{id:guid}/deliveries")]
    [RequirePermission(PermissionCodes.SystemManage)]
    public async Task<ActionResult<PagedResult<WebhookDeliveryDto>>> Deliveries(Guid id, [FromQuery] PagingQuery query, CancellationToken ct) => Ok(await webhooks.DeliveriesAsync(id, query, ct));
}

[ApiController]
[Route("api/documents")]
[Produces("application/json")]
[Authorize(AuthenticationSchemes = AuthSchemes.UserJwt)]
[RequireFeature(SystemConfigKeys.FeatureDocuments)]
public sealed class DocumentsController(IDocumentService documents) : ControllerBase
{
    /// <summary>Files of a Model, Device or DeploymentCampaign. Needs the read permission of that record.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<DocumentDto>>> List([FromQuery] string entityType, [FromQuery] Guid entityId, CancellationToken ct) => Ok(await documents.ListAsync(entityType, entityId, ct));

    [HttpPost]
    [RequestSizeLimit(105 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DocumentDto>> Upload([FromForm] string entityType, [FromForm] Guid entityId, [FromForm] string? description, IFormFile file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        await using var content = file.OpenReadStream();
        return Ok(await documents.UploadAsync(entityType, entityId, file.FileName, description, content, file.Length, ct));
    }

    /// <summary>Always sent as a download, never shown inside the console's own address.</summary>
    [HttpGet("{id:guid}/content")]
    [Produces("application/octet-stream")]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var document = await documents.OpenAsync(id, ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(document.Object.Content, document.ContentType, document.FileName);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await documents.DeleteAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/reports")]
[Produces("application/json")]
[Authorize(AuthenticationSchemes = AuthSchemes.UserJwt)]
[RequireFeature(SystemConfigKeys.FeatureReports)]
public sealed class ReportsController(IReportService reports) : ControllerBase
{
    /// <summary>Reports the signed-in user may open.</summary>
    [HttpGet]
    public ActionResult<IReadOnlyList<ReportInfoDto>> Available() => Ok(reports.Available());

    /// <summary>AI use and cost, compared with the same work in a cloud service.</summary>
    [HttpGet("ai-usage")]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<AiUsageDto>> AiUsage([FromQuery] ReportRangeQuery query, CancellationToken ct) => Ok(await reports.AiUsageAsync(query, ct));

    /// <summary>The report as a CSV file (UTF-8, comma separated).</summary>
    [HttpGet("{name}.csv")]
    [Produces("text/csv")]
    public async Task<IActionResult> Export(string name, [FromQuery] ReportRangeQuery query, CancellationToken ct)
    {
        var rows = await reports.BuildAsync(name, query, ct);
        var text = new StringBuilder();
        foreach (var row in rows)
        {
            text.Append(Csv.Line(row));
        }

        // The mark at the start makes Excel read names with accents or Devanagari correctly.
        return File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())], "text/csv", $"edgeai-{name}-{DateTime.UtcNow:yyyyMMdd}.csv");
    }
}

[ApiController]
[Route("api/system")]
[Produces("application/json")]
public sealed class SystemInfoController(IFeatureService features, JobMonitor jobs, IEnvironmentService environment) : ControllerBase
{
    /// <summary>Is the database connected, is the broker connected, and do the online devices send real or generated data. Answers also during a database outage.</summary>
    [HttpGet("environment")]
    [Authorize(AuthenticationSchemes = AuthSchemes.UserJwt)]
    public async Task<ActionResult<EnvironmentDto>> Environment(CancellationToken ct) => Ok(await environment.GetAsync(ct));

    /// <summary>Which optional modules are on.</summary>
    [HttpGet("features")]
    [Authorize(AuthenticationSchemes = AuthSchemes.UserJwt)]
    public async Task<ActionResult<IReadOnlyDictionary<string, bool>>> Features(CancellationToken ct) => Ok(await features.ListAsync(ct));

    /// <summary>Background jobs of this server: interval, last run, duration and failures since the start.</summary>
    [HttpGet("jobs")]
    [RequirePermission(PermissionCodes.SystemManage)]
    public ActionResult<IReadOnlyList<JobStatusDto>> Jobs() => Ok(jobs.List());
}
