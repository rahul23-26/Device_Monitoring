using EdgeAI.Domain.Enums;

namespace EdgeAI.Application.Telemetry;

/// <summary>Time window of a telemetry query. Defaults to the last hour; the bucket is chosen from the span unless given.</summary>
public sealed record TelemetryRangeQuery
{
    public static readonly TimeSpan MaxSpan = TimeSpan.FromDays(31);
    private const int TargetPoints = 60;
    private const int MaxPoints = 1500;

    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public int? BucketSeconds { get; init; }

    public (DateTimeOffset From, DateTimeOffset To, int BucketSeconds) Resolve(DateTimeOffset now)
    {
        var to = (To ?? now).ToUniversalTime();
        var from = (From ?? to.AddHours(-1)).ToUniversalTime();
        if (from >= to)
        {
            throw Invalid("from", "'from' must be earlier than 'to'.");
        }

        var span = to - from;
        if (span > MaxSpan)
        {
            throw Invalid("from", $"The range may not exceed {MaxSpan.TotalDays:F0} days.");
        }

        var bucket = BucketSeconds ?? Nice(span.TotalSeconds / TargetPoints);
        if (bucket < 1 || span.TotalSeconds / bucket > MaxPoints)
        {
            throw Invalid("bucketSeconds", $"The bucket must be positive and give at most {MaxPoints} points.");
        }

        return (from, to, bucket);
    }

    private static int Nice(double seconds)
    {
        int[] steps = [10, 30, 60, 300, 900, 1800, 3600, 10800, 21600, 43200];
        return steps.FirstOrDefault(s => s >= seconds, 86400);
    }

    private static FluentValidation.ValidationException Invalid(string field, string message) =>
        new([new FluentValidation.Results.ValidationFailure(field, message)]);
}

public sealed record DashboardKpisDto(
    int TotalDevices,
    int OnlineDevices,
    int OfflineDevices,
    int TotalModels,
    int ActiveModelVersions,
    int ActiveDeployments,
    int SuccessfulDeployments,
    int FailedDeployments,
    double AverageInferenceLatencyMs,
    long TotalInferenceRequests,
    double ModelErrorRate,
    ResourceUtilizationDto ResourceUtilization);

/// <summary>Average of the latest sample of every online device.</summary>
public sealed record ResourceUtilizationDto(double CpuPercent, double MemoryPercent, double DiskPercent, int DevicesReporting);

public sealed record DashboardDto(
    DateTimeOffset From,
    DateTimeOffset To,
    DateTimeOffset GeneratedAt,
    DashboardKpisDto Kpis,
    TransferSavingsDto TransferSavings,
    IReadOnlyDictionary<DeviceHealth, int> DevicesByHealth,
    int ActiveDriftAlerts,
    IReadOnlyList<InferencePointDto> Trend,
    bool RealOnly,
    InferenceSourcesDto Sources);

/// <summary>Requests in the period by origin, always for all devices. Unlabelled: stored before devices reported their source.</summary>
public sealed record InferenceSourcesDto(long Real, long Simulated, long Unlabelled);

public sealed record TransferSavingsDto(long RawBytes, long UploadedBytes, double ReductionPercent, double TargetPercent, bool MeetsTarget)
{
    public const double Target = 80;

    public static TransferSavingsDto Create(long raw, long uploaded)
    {
        var reduction = raw <= 0 ? 0 : Math.Round(100d * (raw - uploaded) / raw, 2);
        return new TransferSavingsDto(raw, uploaded, reduction, Target, raw > 0 && reduction >= Target);
    }
}

public sealed record DeviceTransferDto(Guid DeviceId, string DeviceCode, string DeviceName, TransferSavingsDto Savings);

public sealed record TransferSavingsReportDto(DateTimeOffset From, DateTimeOffset To, TransferSavingsDto Total, IReadOnlyList<DeviceTransferDto> Devices);

public sealed record InferencePointDto(
    DateTimeOffset BucketStart,
    long Inferences,
    long Failures,
    long Anomalies,
    double ErrorRate,
    double LatencyAvgMs,
    double LatencyP95Ms,
    double LatencyMaxMs,
    long RawBytes,
    long UploadedBytes);

/// <summary>LatencyP95Ms is the request-weighted mean of the per-window p95 values: devices upload windows, not single requests.</summary>
public sealed record InferenceSummaryDto(
    long Inferences,
    long Failures,
    long Anomalies,
    double ErrorRate,
    double LatencyAvgMs,
    double LatencyP95Ms,
    double LatencyMaxMs,
    TransferSavingsDto TransferSavings);

/// <summary>MaxUploadDelaySeconds shows offline buffering: how long the samples of this bucket waited on the device.</summary>
public sealed record ResourcePointDto(
    DateTimeOffset BucketStart,
    double CpuPercent,
    double MemoryPercent,
    double DiskPercent,
    double? TemperatureC,
    int BufferedItems,
    int Samples,
    double MaxUploadDelaySeconds);

public sealed record DeviceTelemetryDto(
    Guid DeviceId,
    string DeviceCode,
    DateTimeOffset From,
    DateTimeOffset To,
    int BucketSeconds,
    InferenceSummaryDto Summary,
    IReadOnlyList<InferencePointDto> Inference,
    IReadOnlyList<ResourcePointDto> Resources);

public sealed record VersionMetricsDto(Guid VersionId, string Version, ModelVersionStatus Status, int Devices, InferenceSummaryDto Summary);

public sealed record ModelTelemetryDto(
    Guid ModelId,
    string ModelName,
    DateTimeOffset From,
    DateTimeOffset To,
    int BucketSeconds,
    InferenceSummaryDto Summary,
    IReadOnlyList<VersionMetricsDto> Versions,
    IReadOnlyList<InferencePointDto> Series);

public sealed record DeviceMetricsDto(Guid DeviceId, string DeviceCode, string DeviceName, InferenceSummaryDto Summary);

public sealed record VersionTelemetryDto(
    Guid ModelId,
    Guid VersionId,
    string Version,
    DateTimeOffset From,
    DateTimeOffset To,
    int BucketSeconds,
    InferenceSummaryDto Summary,
    IReadOnlyList<DeviceMetricsDto> Devices,
    IReadOnlyList<InferencePointDto> Series);

public sealed record ErrorGroupDto(string Code, long Count, string? SampleMessage, int Devices, DateTimeOffset LastSeenAt);

public sealed record ErrorSourceDto(Guid Id, string Name, long Failures, long Inferences, double ErrorRate);

public sealed record ErrorAnalysisDto(
    DateTimeOffset From,
    DateTimeOffset To,
    long TotalFailures,
    double ErrorRate,
    IReadOnlyList<ErrorGroupDto> ByCode,
    IReadOnlyList<ErrorSourceDto> ByDevice,
    IReadOnlyList<ErrorSourceDto> ByVersion);

public sealed record DriftMetricDto(
    Guid ModelId,
    string ModelName,
    Guid ModelVersionId,
    string Version,
    Guid? DeviceId,
    string? DeviceCode,
    string FeatureName,
    float Psi,
    float MeanShiftZ,
    float BaselineMean,
    float ObservedMean,
    float BaselineStd,
    float ObservedStd,
    int SampleCount,
    DriftLevel Level,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    DateTimeOffset ComputedAt);

public sealed record DriftQuery
{
    public Guid? VersionId { get; init; }
    public Guid? DeviceId { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
}
