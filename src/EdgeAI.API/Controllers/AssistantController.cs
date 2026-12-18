using EdgeAI.API.Authentication;
using EdgeAI.Application.Assistant;
using EdgeAI.Shared.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EdgeAI.API.Controllers;

/// <summary>
/// The AI assistant. Every answer is built from the platform's own records and the language model; the browser sends
/// only which record to look at and in which language. Answers cost money, so each one is stored with its token use.
/// </summary>
[ApiController]
[Route("api/assistant")]
[Authorize(AuthenticationSchemes = AuthSchemes.UserJwt)]
public sealed class AssistantController(IAssistantService assistant, IAssistantChatService chat) : ControllerBase
{
    /// <summary>
    /// The chat: answers the last question of the conversation from the platform data the signed-in person may read. The
    /// browser keeps the conversation; the page is the console address the person is looking at. No permission beyond
    /// sign-in is needed, because each part of the data is included only with the permission its page needs.
    /// </summary>
    [HttpPost("chat")]
    [RequireFeature(SystemConfigKeys.FeatureAssistant)]
    [EnableRateLimiting(RateLimitPolicies.Assistant)]
    public async Task<ActionResult<AssistantChatReplyDto>> Chat([FromBody] AssistantChatRequest request, CancellationToken ct) =>
        Ok(await chat.ChatAsync(request, ct));

    /// <summary>Whether the assistant is switched on and has a key; the console shows its buttons only then.</summary>
    [HttpGet("status")]
    public async Task<ActionResult<AssistantStatusDto>> Status(CancellationToken ct) => Ok(await assistant.StatusAsync(ct));

    /// <summary>Explains a campaign: canary verdicts, failed devices, the rollback and the next steps.</summary>
    [HttpPost("campaigns/{id:guid}/explain")]
    [RequireFeature(SystemConfigKeys.FeatureAssistant)]
    [RequirePermission(PermissionCodes.DeploymentsRead)]
    public async Task<ActionResult<AssistantAnswerDto>> ExplainCampaign(Guid id, [FromQuery] string? language, CancellationToken ct) =>
        Ok(await assistant.ExplainCampaignAsync(id, language ?? "en", ct));

    /// <summary>Judges whether a version is ready for release.</summary>
    [HttpPost("models/{modelId:guid}/versions/{versionId:guid}/review")]
    [RequireFeature(SystemConfigKeys.FeatureAssistant)]
    [RequirePermission(PermissionCodes.ModelsRead)]
    public async Task<ActionResult<AssistantAnswerDto>> ReviewVersion(Guid modelId, Guid versionId, [FromQuery] string? language, CancellationToken ct) =>
        Ok(await assistant.ReviewVersionAsync(modelId, versionId, language ?? "en", ct));

    /// <summary>The state of the fleet over the last day in a few sentences.</summary>
    [HttpPost("briefing")]
    [RequireFeature(SystemConfigKeys.FeatureAssistant)]
    [RequirePermission(PermissionCodes.TelemetryRead)]
    public async Task<ActionResult<AssistantAnswerDto>> Briefing([FromQuery] string? language, CancellationToken ct) =>
        Ok(await assistant.FleetBriefingAsync(language ?? "en", ct));
}
