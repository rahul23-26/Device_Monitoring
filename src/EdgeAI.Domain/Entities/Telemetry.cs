using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Entities;

/// <summary>One aggregated inference window reported by a device. Idempotent on (device_id, batch_id).</summary>
public class InferenceTelemetry
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public Guid ModelVersionId { get; set; }
    public Guid BatchId { get; set; }
    public DateTimeOffset WindowStart { get; set; }
    public DateTimeOffset WindowEnd { get; set; }
    public int InferenceCount { get; set; }
    public int SuccessCount { get; set; }
    public int FailureCount { get; set; }
    public int AnomalyCount { get; set; }
    public float LatencyAvgMs { get; set; }
    public float LatencyP50Ms { get; set; }
    public float LatencyP95Ms { get; set; }
    public float LatencyMaxMs { get; set; }
    /// <summary>Bytes of raw sensor input consumed in the window (what would have been sent without edge inference).</summary>
    public long BytesRawInput { get; set; }
    /// <summary>Bytes actually uploaded for this window.</summary>
    public long BytesUploaded { get; set; }
    /// <summary>JSON per-feature stats {count, mean, std, min, max, histogramCounts[]} for drift.</summary>
    public string? InputStats { get; set; }
    /// <summary>JSON sample of errors [{code, message, count}].</summary>
    public string? ErrorSamples { get; set; }
    /// <summary>JSON top anomalies [{ts, score}].</summary>
    public string? AnomalySamples { get; set; }
    /// <summary>Where the samples of this window came from, as reported by the device.</summary>
    public DeviceDataSource DataSource { get; set; } = DeviceDataSource.Unknown;
    public DateTimeOffset ReceivedAt { get; set; }

    public Device Device { get; set; } = null!;
    public ModelVersion ModelVersion { get; set; } = null!;
}

public class DeviceTelemetry
{
    public long Id { get; set; }
    public Guid DeviceId { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
    public float CpuPercent { get; set; }
    public int MemoryUsedMb { get; set; }
    public int MemoryTotalMb { get; set; }
    public int DiskUsedMb { get; set; }
    public int DiskTotalMb { get; set; }
    public float? TemperatureC { get; set; }
    public long UptimeSeconds { get; set; }
    public long NetworkRxBytes { get; set; }
    public long NetworkTxBytes { get; set; }
    /// <summary>Windows waiting in the offline buffer at sampling time.</summary>
    public int BufferedItems { get; set; }
    public string? AgentVersion { get; set; }
    public Guid? ModelVersionId { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }

    public Device Device { get; set; } = null!;
    public ModelVersion? ModelVersion { get; set; }
}

/// <summary>The newest resource sample of each device. Read from the view device_latest_telemetry.</summary>
public class DeviceLatestTelemetry
{
    public Guid DeviceId { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
    public float CpuPercent { get; set; }
    public int MemoryUsedMb { get; set; }
    public int MemoryTotalMb { get; set; }
    public int DiskUsedMb { get; set; }
    public int DiskTotalMb { get; set; }
    public int BufferedItems { get; set; }
}

public class ModelDriftMetric
{
    public long Id { get; set; }
    public Guid ModelVersionId { get; set; }
    /// <summary>Null for fleet-level aggregation.</summary>
    public Guid? DeviceId { get; set; }
    public required string FeatureName { get; set; }
    public DateTimeOffset WindowStart { get; set; }
    public DateTimeOffset WindowEnd { get; set; }
    public float Psi { get; set; }
    public float MeanShiftZ { get; set; }
    public float BaselineMean { get; set; }
    public float ObservedMean { get; set; }
    public float BaselineStd { get; set; }
    public float ObservedStd { get; set; }
    public int SampleCount { get; set; }
    public DriftLevel DriftLevel { get; set; }
    public DateTimeOffset ComputedAt { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
    public Device? Device { get; set; }
}
