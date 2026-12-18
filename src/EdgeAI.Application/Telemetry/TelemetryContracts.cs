using EdgeAI.Shared.Agent;

namespace EdgeAI.Application.Telemetry;

/// <summary>Durable, idempotent storage of device uploads. Returns only after the rows are committed.</summary>
public interface ITelemetryStore
{
    /// <summary>Stores the windows and returns how many were new; windows already held are left untouched.</summary>
    Task<int> InsertWindowsAsync(Guid deviceId, IReadOnlyList<InferenceWindow> windows, DateTimeOffset receivedAt, CancellationToken ct);
    Task<int> InsertSamplesAsync(Guid deviceId, IReadOnlyList<DeviceSample> samples, DateTimeOffset receivedAt, CancellationToken ct);
}

public interface ITelemetryIngestService
{
    Task<TelemetryAck> IngestInferenceAsync(InferenceTelemetryBatch batch, CancellationToken ct);
    Task<TelemetryAck> IngestDeviceAsync(DeviceTelemetryBatch batch, CancellationToken ct);
}

public interface ITelemetryQueryService
{
    /// <param name="realOnly">Counts only devices and results with a real data source; generated and unlabelled data is left out.</param>
    Task<DashboardDto> DashboardAsync(TimeSpan range, bool realOnly, CancellationToken ct);
    Task<DeviceTelemetryDto> DeviceAsync(Guid deviceId, TelemetryRangeQuery query, CancellationToken ct);
    Task<ModelTelemetryDto> ModelAsync(Guid modelId, TelemetryRangeQuery query, CancellationToken ct);
    Task<VersionTelemetryDto> VersionAsync(Guid modelId, Guid versionId, TelemetryRangeQuery query, CancellationToken ct);
    Task<ErrorAnalysisDto> ErrorsAsync(TelemetryRangeQuery query, CancellationToken ct);
    Task<TransferSavingsReportDto> TransferSavingsAsync(TelemetryRangeQuery query, CancellationToken ct);
}

public interface IDriftQueryService
{
    /// <summary>Latest fleet-level result per released model version and feature.</summary>
    Task<IReadOnlyList<DriftMetricDto>> OverviewAsync(CancellationToken ct);
    Task<IReadOnlyList<DriftMetricDto>> ModelAsync(Guid modelId, DriftQuery query, CancellationToken ct);
    /// <summary>Features (fleet or device level) whose latest result is Warning or Critical.</summary>
    Task<IReadOnlyList<DriftMetricDto>> AlertsAsync(CancellationToken ct);
}

/// <summary>Periodic evaluation, driven by the monitoring worker.</summary>
public interface IMonitoringService
{
    /// <summary>Grades device health from recent telemetry and raises alerts on changes. Returns the number of devices whose grade changed.</summary>
    Task<int> EvaluateDeviceHealthAsync(CancellationToken ct);
    /// <summary>Compares recent input statistics with each model's baseline. Returns the number of metrics stored.</summary>
    Task<int> EvaluateDriftAsync(CancellationToken ct);
    /// <summary>Deletes telemetry older than the configured retention. Returns the number of rows removed.</summary>
    Task<int> ApplyRetentionAsync(CancellationToken ct);
}
