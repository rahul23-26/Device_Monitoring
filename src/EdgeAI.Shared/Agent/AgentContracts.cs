using System.Text.Json;
using System.Text.Json.Serialization;

namespace EdgeAI.Shared.Agent;

// ------------------------------------------------------------------------------------------------------
// Contracts between the platform and the edge agent. Shared so both sides serialise the same shapes with
// source-generated JSON (Native AOT on the agent). Enum values travel as strings.
// ------------------------------------------------------------------------------------------------------

/// <summary>POST /api/devices/register (anonymous + one-time enrollment token).</summary>
public sealed record RegisterDeviceRequest(
    string EnrollmentToken,
    string DeviceCode,
    string Name,
    string DeviceClassCode,
    string CsrPem,
    string AgentVersion,
    string OsVersion,
    HardwareInfo Hardware,
    string? Hostname = null);

public sealed record HardwareInfo(string Architecture, int CpuCount, int MemoryTotalMb, int DiskTotalMb, string? Model);

public sealed record RegisterDeviceResponse(
    Guid DeviceId,
    string DeviceCode,
    string CertificatePem,
    string CaChainPem,
    DateTimeOffset CertificateExpiresAt,
    AgentEndpoints Endpoints,
    IReadOnlyList<TrustedKey> SigningKeys,
    AgentConfiguration Configuration,
    DateTimeOffset ServerTime);

public sealed record AgentEndpoints(string ApiBaseUrl, string MqttHost, int MqttPort, bool MqttTls);

public sealed record TrustedKey(string KeyId, string PublicKeyPem);

/// <summary>GET /api/agent/me.</summary>
public sealed record AgentMeResponse(
    Guid DeviceId,
    string DeviceCode,
    DateTimeOffset ServerTime,
    AgentConfiguration Configuration,
    Guid? ExpectedModelVersionId,
    IReadOnlyList<TrustedKey> SigningKeys,
    DateTimeOffset CertificateExpiresAt);

/// <summary>Device configuration pushed at registration and via ConfigCommand.</summary>
public sealed record AgentConfiguration(
    int WindowSeconds,
    int UploadIntervalSeconds,
    int HeartbeatIntervalSeconds,
    int ResourceSampleIntervalSeconds,
    int BufferMaxMb,
    double AnomalyThreshold,
    string SensorSource,
    int SensorRateHz,
    SimulationSwitches? Simulation)
{
    public static readonly AgentConfiguration Default = new(10, 15, 30, 30, 256, 1.0, "simulated", 10, null);
}

/// <summary>
/// Fault-injection switches for the demo. A disconnect always ends by itself after DisconnectSeconds, because a
/// disconnected device cannot receive the command to reconnect.
/// </summary>
public sealed record SimulationSwitches(bool Disconnected, bool CpuSpike, double InferenceErrorRate, double FeatureDrift, double AnomalyRate, int DisconnectSeconds = 120);

// ---- MQTT commands (server -> device), topic edgeai/devices/{deviceCode}/commands

public static class CommandTypes
{
    public const string Deploy = "Deploy";
    public const string Rollback = "Rollback";
    public const string Config = "Config";
    public const string Ping = "Ping";
}

/// <summary>Envelope: `type` selects the payload. One record keeps the AOT serialiser simple (no polymorphism).</summary>
public sealed record DeviceCommand(
    string Type,
    Guid CommandId,
    DateTimeOffset IssuedAt,
    DeployCommand? Deploy,
    RollbackCommand? Rollback,
    AgentConfiguration? Config);

/// <summary>GET /api/agent/commands: commands waiting for the device, oldest first. Used when the device has no broker session.</summary>
public sealed record DeviceCommandBatch(IReadOnlyList<DeviceCommand> Commands);

public sealed record DeployCommand(Guid CampaignId, Guid TargetId, Guid PackageId, Guid VersionId, string DownloadUrl, string Sha256, long SizeBytes, int HealthCheckMaxLatencyMs);

public sealed record RollbackCommand(Guid CampaignId, Guid TargetId, Guid ToVersionId, string Reason);

// ---- device -> server

/// <summary>Published on edgeai/devices/{deviceCode}/deployments/{campaignId}; HTTP fallback POST /api/agent/deployments/{campaignId}/progress.</summary>
public sealed record DeploymentProgress(Guid CampaignId, Guid TargetId, string Status, string? ErrorCode, string? Message, int? HealthCheckLatencyMs, Guid? ActiveVersionId, DateTimeOffset At);

/// <summary>Target statuses an agent reports (subset of the server's TargetStatus).</summary>
public static class ProgressStatus
{
    public const string Downloading = "Downloading";
    public const string Verifying = "Verifying";
    public const string Installing = "Installing";
    public const string Installed = "Installed";
    public const string Healthy = "Healthy";
    public const string Failed = "Failed";
    public const string RolledBack = "RolledBack";
}

/// <summary>Retained presence message with Last-Will (online=false) on edgeai/devices/{deviceCode}/status.</summary>
public sealed record Presence(bool Online, string AgentVersion, Guid? CurrentVersionId, DateTimeOffset At);

/// <summary>POST /api/devices/{id}/certificates/renew (mTLS): a fresh CSR for the same device key or a rotated one.</summary>
public sealed record RenewCertificateRequest(string CsrPem);

public sealed record RenewCertificateResponse(Guid DeviceId, string CertificatePem, string CaChainPem, DateTimeOffset CertificateExpiresAt);

/// <summary>POST /api/agent/heartbeat.</summary>
public sealed record Heartbeat(string AgentVersion, long UptimeSeconds, Guid? CurrentVersionId, int BufferedItems, DateTimeOffset At);

// ---- telemetry

public sealed record FeatureStats(int Count, double Mean, double Std, double Min, double Max, IReadOnlyList<long> HistogramCounts);

public sealed record ErrorSample(string Code, string Message, int Count);

public sealed record AnomalySample(DateTimeOffset Ts, double Score);

/// <summary>One aggregated inference window. BatchId is client-generated (UUIDv7) for idempotent upload.</summary>
public sealed record InferenceWindow(
    Guid BatchId,
    Guid ModelVersionId,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    int InferenceCount,
    int SuccessCount,
    int FailureCount,
    int AnomalyCount,
    float LatencyAvgMs,
    float LatencyP50Ms,
    float LatencyP95Ms,
    float LatencyMaxMs,
    long BytesRawInput,
    long BytesUploaded,
    IReadOnlyDictionary<string, FeatureStats>? InputStats,
    IReadOnlyList<ErrorSample>? ErrorSamples,
    IReadOnlyList<AnomalySample>? AnomalySamples);

public sealed record DeviceSample(
    Guid SampleId,
    DateTimeOffset CollectedAt,
    float CpuPercent,
    int MemoryUsedMb,
    int MemoryTotalMb,
    int DiskUsedMb,
    int DiskTotalMb,
    float? TemperatureC,
    long UptimeSeconds,
    long NetworkRxBytes,
    long NetworkTxBytes,
    int BufferedItems,
    string AgentVersion,
    Guid? ModelVersionId);

public sealed record InferenceTelemetryBatch(IReadOnlyList<InferenceWindow> Windows);

public sealed record DeviceTelemetryBatch(IReadOnlyList<DeviceSample> Samples);

/// <summary>202 response: every id the server now holds (new or already stored), and ids it will never accept (the agent drops them).</summary>
public sealed record TelemetryAck(IReadOnlyList<Guid> AcceptedIds, int Stored, int Duplicates, IReadOnlyList<Guid>? RejectedIds = null);

/// <summary>Sensor stream sample (MQTT sensors/{deviceId}/stream or the simulator).</summary>
public sealed record SensorSample(DateTimeOffset Ts, IReadOnlyDictionary<string, double> Features);

/// <summary>Local inference service contract (ai-services/model-inference).</summary>
public sealed record LocalInferLoadRequest(string ModelPath, string Format, int Threads);

public sealed record LocalInferRequest(IReadOnlyList<float> Input, IReadOnlyList<int> Shape);

public sealed record LocalInferResponse(IReadOnlyList<float> Output, IReadOnlyList<int> Shape, double LatencyMs);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RegisterDeviceRequest))]
[JsonSerializable(typeof(RegisterDeviceResponse))]
[JsonSerializable(typeof(AgentMeResponse))]
[JsonSerializable(typeof(AgentConfiguration))]
[JsonSerializable(typeof(DeviceCommand))]
[JsonSerializable(typeof(DeviceCommandBatch))]
[JsonSerializable(typeof(DeploymentProgress))]
[JsonSerializable(typeof(Presence))]
[JsonSerializable(typeof(Heartbeat))]
[JsonSerializable(typeof(RenewCertificateRequest))]
[JsonSerializable(typeof(RenewCertificateResponse))]
[JsonSerializable(typeof(InferenceWindow))]
[JsonSerializable(typeof(DeviceSample))]
[JsonSerializable(typeof(InferenceTelemetryBatch))]
[JsonSerializable(typeof(DeviceTelemetryBatch))]
[JsonSerializable(typeof(TelemetryAck))]
[JsonSerializable(typeof(SensorSample))]
[JsonSerializable(typeof(LocalInferLoadRequest))]
[JsonSerializable(typeof(LocalInferRequest))]
[JsonSerializable(typeof(LocalInferResponse))]
[JsonSerializable(typeof(Dictionary<string, double>))]
[JsonSerializable(typeof(JsonElement))]
public sealed partial class AgentJsonContext : JsonSerializerContext;
