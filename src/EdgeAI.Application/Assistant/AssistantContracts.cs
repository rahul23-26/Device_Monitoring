using System.Text.Json;

namespace EdgeAI.Application.Assistant;

/// <summary>
/// One call to the language model. The platform builds the prompt and the JSON schema of the answer; the client
/// only transports them. Nothing in the prompt comes from the browser: the service reads the platform's own records.
/// </summary>
public sealed record AssistantPrompt(string System, string User, JsonElement Schema, string Purpose);

/// <summary>What came back: the JSON text that matches the schema, the model that answered and the tokens used.</summary>
public sealed record AssistantCompletion(string Json, string Model, long InputTokens, long OutputTokens, bool Refused, string? RefusalReason);

/// <summary>Transport to the language model. The implementation in Infrastructure uses the Anthropic SDK.</summary>
public interface IAssistantClient
{
    /// <summary>False while no key is configured; the console then hides the assistant.</summary>
    bool Configured { get; }

    /// <summary>Human-readable name of the service behind the client, shown on the status card.</summary>
    string Provider { get; }
    string Model { get; }
    decimal InputPricePerMillion { get; }
    decimal OutputPricePerMillion { get; }
    Task<AssistantCompletion> CompleteAsync(AssistantPrompt prompt, CancellationToken ct);
}

public sealed record AssistantStatusDto(bool Enabled, bool Configured, string? Model, string Provider);

/// <summary>One point the assistant makes, with its weight.</summary>
public sealed record AssistantFinding(string Title, string Detail, string Severity);

/// <summary>
/// The answer shown in the console. <c>Verdict</c> is a short label (for example "Roll back was correct" or
/// "Do not release"), <c>Confidence</c> is low, medium or high as judged by the model from the data it was given.
/// </summary>
public sealed record AssistantAnswerDto(
    Guid Id,
    string Kind,
    string? EntityType,
    Guid? EntityId,
    string Verdict,
    string Summary,
    IReadOnlyList<AssistantFinding> Findings,
    IReadOnlyList<string> Actions,
    string Confidence,
    string Model,
    long InputTokens,
    long OutputTokens,
    decimal CostUsd,
    int DurationMs,
    bool Cached,
    DateTimeOffset CreatedAt);

public sealed record AssistantUsageDto(int Requests, long InputTokens, long OutputTokens, decimal CostUsd);

public interface IAssistantService
{
    Task<AssistantStatusDto> StatusAsync(CancellationToken ct);
    /// <summary>Why a campaign is where it is: canary verdicts, failed devices, the rollback and what to do next.</summary>
    Task<AssistantAnswerDto> ExplainCampaignAsync(Guid campaignId, string language, CancellationToken ct);
    /// <summary>Whether a version is ready for release, from its evaluation, the earlier versions and the drift on the model.</summary>
    Task<AssistantAnswerDto> ReviewVersionAsync(Guid modelId, Guid versionId, string language, CancellationToken ct);
    /// <summary>The state of the fleet in a few sentences: what needs attention first.</summary>
    Task<AssistantAnswerDto> FleetBriefingAsync(string language, CancellationToken ct);
    Task<AssistantUsageDto> UsageAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}
