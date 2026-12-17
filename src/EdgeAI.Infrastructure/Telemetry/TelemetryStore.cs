using System.Text.Json;
using EdgeAI.Application.Common;
using EdgeAI.Application.Telemetry;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Shared.Agent;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace EdgeAI.Infrastructure.Telemetry;

/// <summary>One statement per upload: the rows travel as JSON and conflicts on the natural key are skipped, so re-sent batches are harmless.</summary>
public sealed class TelemetryStore(EdgeAiDbContext db) : ITelemetryStore
{
    private const string InsertWindows = """
        INSERT INTO inference_telemetry (device_id, model_version_id, batch_id, window_start, window_end, inference_count, success_count, failure_count,
            anomaly_count, latency_avg_ms, latency_p50_ms, latency_p95_ms, latency_max_ms, bytes_raw_input, bytes_uploaded, input_stats, error_samples, anomaly_samples, data_source, received_at)
        SELECT @device_id, "modelVersionId", "batchId", "windowStart", "windowEnd", "inferenceCount", "successCount", "failureCount",
            "anomalyCount", "latencyAvgMs", "latencyP50Ms", "latencyP95Ms", "latencyMaxMs", "bytesRawInput", "bytesUploaded", "inputStats", "errorSamples", "anomalySamples", "dataSource", @received_at
        FROM jsonb_to_recordset(@rows) AS r("modelVersionId" uuid, "batchId" uuid, "windowStart" timestamptz, "windowEnd" timestamptz, "inferenceCount" int, "successCount" int, "failureCount" int,
            "anomalyCount" int, "latencyAvgMs" real, "latencyP50Ms" real, "latencyP95Ms" real, "latencyMaxMs" real, "bytesRawInput" bigint, "bytesUploaded" bigint, "inputStats" jsonb, "errorSamples" jsonb, "anomalySamples" jsonb, "dataSource" text)
        ON CONFLICT (device_id, batch_id) DO NOTHING
        """;

    private const string InsertSamples = """
        INSERT INTO device_telemetry (device_id, collected_at, cpu_percent, memory_used_mb, memory_total_mb, disk_used_mb, disk_total_mb, temperature_c,
            uptime_seconds, network_rx_bytes, network_tx_bytes, buffered_items, agent_version, model_version_id, received_at)
        SELECT @device_id, "collectedAt", "cpuPercent", "memoryUsedMb", "memoryTotalMb", "diskUsedMb", "diskTotalMb", "temperatureC",
            "uptimeSeconds", "networkRxBytes", "networkTxBytes", "bufferedItems", "agentVersion", "modelVersionId", @received_at
        FROM jsonb_to_recordset(@rows) AS r("collectedAt" timestamptz, "cpuPercent" real, "memoryUsedMb" int, "memoryTotalMb" int, "diskUsedMb" int, "diskTotalMb" int, "temperatureC" real,
            "uptimeSeconds" bigint, "networkRxBytes" bigint, "networkTxBytes" bigint, "bufferedItems" int, "agentVersion" text, "modelVersionId" uuid)
        ON CONFLICT (device_id, collected_at) DO NOTHING
        """;

    public Task<int> InsertWindowsAsync(Guid deviceId, IReadOnlyList<InferenceWindow> windows, DateTimeOffset receivedAt, CancellationToken ct) =>
        ExecuteAsync(InsertWindows, deviceId, windows, receivedAt, ct);

    public Task<int> InsertSamplesAsync(Guid deviceId, IReadOnlyList<DeviceSample> samples, DateTimeOffset receivedAt, CancellationToken ct) =>
        ExecuteAsync(InsertSamples, deviceId, samples, receivedAt, ct);

    private Task<int> ExecuteAsync<T>(string sql, Guid deviceId, IReadOnlyList<T> rows, DateTimeOffset receivedAt, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            sql,
            [
                new NpgsqlParameter<Guid>("device_id", deviceId),
                new NpgsqlParameter<DateTimeOffset>("received_at", receivedAt.ToUniversalTime()),
                new NpgsqlParameter("rows", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(rows, JsonDefaults.Options) },
            ],
            ct);
}
