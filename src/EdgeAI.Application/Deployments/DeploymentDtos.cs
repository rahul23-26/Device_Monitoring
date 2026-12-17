using System.Text.Json;
using EdgeAI.Application.Approvals;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Rules;
using FluentValidation;

namespace EdgeAI.Application.Deployments;

// ------------------------------------------------------------------------------------------------ requests

public sealed record CreateCampaignRequest(
    string Name,
    string? Description,
    Guid ModelVersionId,
    IReadOnlyList<Guid> DeviceGroupIds,
    int? CanaryPercent = null,
    int? HealthWindowSeconds = null,
    decimal? MaxErrorRate = null,
    int? MaxP95LatencyMs = null,
    int? MinInferenceSamples = null,
    bool AutoRollback = true,
    int? OfflineGraceMinutes = null,
    DateTimeOffset? ScheduledAt = null);

public sealed record UpdateCampaignRequest(
    string Name,
    string? Description,
    Guid ModelVersionId,
    IReadOnlyList<Guid> DeviceGroupIds,
    int CanaryPercent,
    int HealthWindowSeconds,
    decimal MaxErrorRate,
    int MaxP95LatencyMs,
    int MinInferenceSamples,
    bool AutoRollback,
    int OfflineGraceMinutes,
    DateTimeOffset? ScheduledAt);

public sealed record RollbackRequest(string Reason);

public sealed class CreateCampaignRequestValidator : AbstractValidator<CreateCampaignRequest>
{
    public CreateCampaignRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(1024);
        RuleFor(x => x.ModelVersionId).NotEmpty();
        RuleFor(x => x.DeviceGroupIds).NotEmpty().Must(g => g.Count <= 100).WithMessage("At most 100 groups per campaign.");
        RuleFor(x => x.CanaryPercent).InclusiveBetween(1, 100).When(x => x.CanaryPercent.HasValue);
        RuleFor(x => x.HealthWindowSeconds).InclusiveBetween(1, 86_400).When(x => x.HealthWindowSeconds.HasValue);
        RuleFor(x => x.MaxErrorRate).InclusiveBetween(0, 1).When(x => x.MaxErrorRate.HasValue);
        RuleFor(x => x.MaxP95LatencyMs).InclusiveBetween(1, 60_000).When(x => x.MaxP95LatencyMs.HasValue);
        RuleFor(x => x.MinInferenceSamples).InclusiveBetween(0, 1_000_000).When(x => x.MinInferenceSamples.HasValue);
        RuleFor(x => x.OfflineGraceMinutes).InclusiveBetween(0, 10_080).When(x => x.OfflineGraceMinutes.HasValue);
    }
}

public sealed class UpdateCampaignRequestValidator : AbstractValidator<UpdateCampaignRequest>
{
    public UpdateCampaignRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(1024);
        RuleFor(x => x.ModelVersionId).NotEmpty();
        RuleFor(x => x.DeviceGroupIds).NotEmpty().Must(g => g.Count <= 100).WithMessage("At most 100 groups per campaign.");
        RuleFor(x => x.CanaryPercent).InclusiveBetween(1, 100);
        RuleFor(x => x.HealthWindowSeconds).InclusiveBetween(1, 86_400);
        RuleFor(x => x.MaxErrorRate).InclusiveBetween(0, 1);
        RuleFor(x => x.MaxP95LatencyMs).InclusiveBetween(1, 60_000);
        RuleFor(x => x.MinInferenceSamples).InclusiveBetween(0, 1_000_000);
        RuleFor(x => x.OfflineGraceMinutes).InclusiveBetween(0, 10_080);
    }
}

public sealed class RollbackRequestValidator : AbstractValidator<RollbackRequest>
{
    public RollbackRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(1024);
}

// ------------------------------------------------------------------------------------------------ queries

public sealed record CampaignListQuery : PagingQuery
{
    public CampaignStatus? Status { get; init; }
    public Guid? ModelVersionId { get; init; }
    public Guid? ModelId { get; init; }
    public Guid? GroupId { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
}

public sealed record TargetListQuery : PagingQuery
{
    public TargetStatus? Status { get; init; }
    public DeploymentWave? Wave { get; init; }
}

public sealed record RollbackListQuery : PagingQuery
{
    public RollbackTrigger? Trigger { get; init; }
    public RollbackStatus? Status { get; init; }
    public Guid? CampaignId { get; init; }
}

// ------------------------------------------------------------------------------------------------ views

public sealed record CampaignGroupDto(Guid Id, string Name);

public sealed record WaveSummaryDto(DeploymentWave Wave, int Total, IReadOnlyDictionary<string, int> ByStatus);

public sealed record HealthSnapshotDto(
    HealthVerdict Verdict,
    string Reason,
    int TargetsTotal,
    int TargetsHealthy,
    int TargetsFailed,
    int TargetsPending,
    int InferenceCount,
    int FailureCount,
    double ErrorRate,
    float P95LatencyMs,
    int ElapsedSeconds,
    DateTimeOffset EvaluatedAt);

public sealed record CampaignDto(
    Guid Id,
    string Name,
    string? Description,
    Guid ModelVersionId,
    Guid ModelId,
    string ModelName,
    string Version,
    CampaignStatus Status,
    int CanaryPercent,
    int HealthWindowSeconds,
    decimal MaxErrorRate,
    int MaxP95LatencyMs,
    int MinInferenceSamples,
    bool AutoRollback,
    int OfflineGraceMinutes,
    DateTimeOffset? ScheduledAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CanaryStartedAt,
    DateTimeOffset? CanaryPassedAt,
    DateTimeOffset? CompletedAt,
    string? FailureReason,
    IReadOnlyList<CampaignGroupDto> Groups,
    int TargetsTotal,
    IReadOnlyList<WaveSummaryDto> Waves,
    HealthSnapshotDto? LatestHealth,
    Guid? LatestRollbackId,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool ApprovalRequired,
    ApprovalDto? Approval);

public sealed record TargetDto(
    Guid Id,
    Guid CampaignId,
    Guid DeviceId,
    string DeviceCode,
    string DeviceName,
    string DeviceClassCode,
    DeploymentWave Wave,
    TargetStatus Status,
    Guid? PreviousVersionId,
    string? LastError,
    int AttemptCount,
    DateTimeOffset? NotifiedAt,
    DateTimeOffset? InstalledAt,
    DateTimeOffset? HealthyAt,
    DateTimeOffset? FailedAt,
    DateTimeOffset? RolledBackAt,
    int? HealthCheckLatencyMs,
    DateTimeOffset UpdatedAt);

public sealed record HistoryEntryDto(long Id, Guid CampaignId, Guid? TargetId, string EventType, string? FromStatus, string? ToStatus, ActorType ActorType, Guid? ActorId, JsonElement? Details, DateTimeOffset OccurredAt);

public sealed record DeviceValidationDto(Guid DeviceId, string DeviceCode, string DeviceName, string DeviceClassCode, DeviceStatus Status, Guid? CurrentModelVersionId, bool IsCompatible, string? Reason);

public sealed record ValidationReportDto(Guid? CampaignId, Guid ModelVersionId, bool IsValid, int DeviceCount, int IncompatibleCount, int MaintenanceCount, int OfflineCount, int CanaryCount, IReadOnlyList<DeviceValidationDto> Devices);

public sealed record RollbackRecordDto(
    Guid Id,
    Guid CampaignId,
    string CampaignName,
    RollbackTrigger TriggerType,
    string TriggerReason,
    Guid FromVersionId,
    string FromVersion,
    Guid? ToVersionId,
    string? ToVersion,
    DateTimeOffset DetectedAt,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    int? DurationMs,
    int DevicesTotal,
    int DevicesRolledBack,
    int DevicesFailed,
    RollbackStatus Status,
    Guid? InitiatedBy,
    int SlaSeconds,
    bool? WithinSla);

public sealed record RollbackDetailDto(RollbackRecordDto Record, IReadOnlyList<TargetDto> Targets);

/// <summary>Pushed to SSE subscribers of a campaign.</summary>
public sealed record CampaignEvent(Guid CampaignId, string Type, DateTimeOffset At, object? Data);

public static class CampaignEventTypes
{
    public const string Campaign = "campaign";
    public const string Target = "target";
    public const string Health = "health";
    public const string Rollback = "rollback";
}
