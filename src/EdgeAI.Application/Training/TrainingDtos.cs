using EdgeAI.Application.Common;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Application.Training;

/// <summary>A device's training readings on the platform, for one set of features.</summary>
public sealed record TrainingDatasetDto(
    Guid Id,
    Guid DeviceId,
    string DeviceCode,
    string DeviceName,
    string DeviceClass,
    string? DeviceCategory,
    string SchemaKey,
    IReadOnlyList<string> Features,
    long SampleCount,
    long? DeviceSampleCount,
    DateTimeOffset? FirstReadingAt,
    DateTimeOffset? LastReadingAt,
    string? CurrentModel,
    bool OwnModel);

/// <summary>One automatic training, on a device or on the platform.</summary>
public sealed record TrainingRunDto(
    Guid Id,
    TrainingScope Scope,
    TrainingLocation TrainedOn,
    Guid? DeviceId,
    string? DeviceCode,
    string? DeviceClass,
    string? DeviceCategory,
    IReadOnlyList<string> DeviceCodes,
    string SchemaKey,
    IReadOnlyList<string> Features,
    IReadOnlyList<string> LeftOut,
    int Samples,
    int TrainingSamples,
    int HoldoutSamples,
    int? Components,
    double? ExplainedVariance,
    double? Threshold,
    double? FalseAlarmRate,
    double? CurrentFalseAlarmRate,
    string? CurrentModelVersion,
    TrainingRunStatus Status,
    string Reason,
    Guid? ModelId,
    string? ModelName,
    Guid? ModelVersionId,
    string? ModelVersion,
    Guid? CampaignId,
    IReadOnlyList<SharedDeviceResultDto> DeviceResults,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt);

/// <summary>How a shared model did on one device's newest readings.</summary>
public sealed record SharedDeviceResultDto(string DeviceCode, int Samples, double FalseAlarmRate, bool Fits);

/// <summary>Devices of one class that deliver the same readings: candidates for one shared model.</summary>
public sealed record SharedGroupDto(
    string GroupKey,
    Guid DeviceClassId,
    string DeviceClass,
    string? DeviceCategory,
    string SchemaKey,
    IReadOnlyList<string> Features,
    IReadOnlyList<string> DeviceCodes,
    IReadOnlyList<string> ReadyDeviceCodes,
    long SampleCount,
    bool Ready,
    string State,
    TrainingRunDto? LatestRun);

public sealed record TrainingSettingsDto(
    bool Enabled,
    bool AutoDeployDeviceModels,
    int MinSamples,
    int SharedMinDevices,
    double MaxFalseAlarmRate,
    double SharedRetrainGrowth,
    int ReadingsRetentionDays);

public sealed record TrainingOverviewDto(
    TrainingSettingsDto Settings,
    IReadOnlyList<TrainingDatasetDto> Datasets,
    IReadOnlyList<SharedGroupDto> SharedGroups,
    IReadOnlyList<TrainingRunDto> RecentRuns,
    int DevicesWithOwnModel,
    int RunsLast24Hours,
    int AwaitingApproval);

public sealed record TrainingRunListQuery : PagingQuery
{
    public Guid? DeviceId { get; init; }
    public TrainingScope? Scope { get; init; }
    public TrainingRunStatus? Status { get; init; }
}

/// <summary>Result of the platform's shared training pass.</summary>
public sealed record SharedTrainingResultDto(int Groups, int Trained, IReadOnlyList<TrainingRunDto> Runs);
