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
    /// <summary>What a new device starts with. It reads its own machine: generated data has to be asked for.</summary>
    public static readonly AgentConfiguration Default = new(10, 15, 30, 30, 256, 1.0, SensorSources.System, 10, null);
}

/// <summary>Where the samples a device runs its model on come from.</summary>
public static class SensorSources
{
    /// <summary>Metrics of the machine the agent runs on.</summary>
    public const string System = "system";
    /// <summary>How many values the system source delivers per sample; a model fed by it must take this many.</summary>
    public const int SystemFeatureCount = 10;
    /// <summary>Sensors that publish on a broker the agent can reach.</summary>
    public const string Mqtt = "mqtt";
    /// <summary>Generated signal for demonstrations. Never used unless it is configured.</summary>
    public const string Simulated = "simulated";

    public static readonly IReadOnlyList<string> All = [System, Mqtt, Simulated];
}

/// <summary>
/// Fault-injection switches for the demo. A disconnect always ends by itself after DisconnectSeconds, because a
/// disconnected device cannot receive the command to reconnect.
/// </summary>
public sealed record SimulationSwitches(bool Disconnected, bool CpuSpike, double InferenceErrorRate, double FeatureDrift, double AnomalyRate, int DisconnectSeconds = 120)
{
    /// <summary>At least one switch is on.</summary>
    [JsonIgnore]
    public bool Any => Disconnected || CpuSpike || ChangesInference;

    /// <summary>Results of the model are no longer those of the real input.</summary>
    [JsonIgnore]
    public bool ChangesInference => InferenceErrorRate > 0 || FeatureDrift > 0 || AnomalyRate > 0;
}

// ---- MQTT commands (server -> device), topic edge/{deviceCode}/deployment/command

public static class CommandTypes
{
    public const string Deploy = "Deploy";
    public const string Rollback = "Rollback";
    public const string Config = "Config";
    public const string Ping = "Ping";
}

/// <summary>Query of GET /api/agent/target: what the device says about the model it runs.</summary>
public static class TargetQuery
{
    public const string Running = "running";

    /// <summary>The device runs no model: it was set up again, or its storage was replaced or emptied.</summary>
    public const string NoModel = "none";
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

/// <summary>Published on edge/{deviceCode}/deployment/status; HTTP fallback POST /api/agent/deployments/{campaignId}/progress.</summary>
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

/// <summary>Retained presence message with Last-Will (online=false) on edge/{deviceCode}/status.</summary>
public sealed record Presence(bool Online, string AgentVersion, Guid? CurrentVersionId, DateTimeOffset At);

/// <summary>POST /api/devices/{id}/certificates/renew (mTLS): a fresh CSR for the same device key or a rotated one.</summary>
public sealed record RenewCertificateRequest(string CsrPem);

public sealed record RenewCertificateResponse(Guid DeviceId, string CertificatePem, string CaChainPem, DateTimeOffset CertificateExpiresAt);

/// <summary>
/// Published on edge/{deviceCode}/heartbeat; POST /api/agent/heartbeat without a broker session.
/// SensorSource is what the agent really reads (see <see cref="SensorSources"/>), which can differ from the platform's configuration;
/// null from agents older than 0.2. TestFaults: a fault switch is changing the data right now.
/// </summary>
/// <summary>The model runtime the agent really loaded: its name, version and the execution providers it offers.</summary>
public sealed record RuntimeInfo(string Name, string Version, IReadOnlyList<string> ExecutionProviders);

/// <param name="Runtime">Sent by agents that can say which runtime they carry; null from older agents, and then nothing is assumed.</param>
public sealed record Heartbeat(string AgentVersion, long UptimeSeconds, Guid? CurrentVersionId, int BufferedItems, DateTimeOffset At, string? SensorSource = null, bool TestFaults = false, RuntimeInfo? Runtime = null);

// ---- problems the agent reports

/// <summary>
/// One problem the agent saw on its device: a failure of its own, an entry of the operating system's error log, a resource
/// running out. Repeats of the same <see cref="Code"/> are counted in <see cref="Count"/> instead of being sent one by one.
/// </summary>
/// <param name="Component">What failed, for example "agent.buffer" or "windows.System".</param>
/// <param name="Code">Stable code of the problem, for example "device.disk_low"; the platform keeps one open error per device and code.</param>
/// <param name="Category">One of Connection, Authentication, Timeout, Protocol, Configuration, DataQuality, Device, Runtime, Deployment, NotSupported, Unknown.</param>
/// <param name="Severity">Info, Warning, Error or Critical.</param>
/// <param name="Message">What happened, in words for the operator.</param>
/// <param name="Detail">The original words: an exception, the event text of the operating system, the last lines of the log.</param>
/// <param name="FirstAt">When it happened first since the last report.</param>
/// <param name="LastAt">When it happened last.</param>
/// <param name="Count">How often it happened since the last report; 0 when the report only says that it is over.</param>
/// <param name="Fixed">True: the agent repaired it, or it went away. The platform closes the open error of the same code.</param>
/// <param name="Fix">What the agent did about it, in words for the operator.</param>
public sealed record AgentErrorReport(
    string Component,
    string Code,
    string Category,
    string Severity,
    string Message,
    string? Detail,
    DateTimeOffset FirstAt,
    DateTimeOffset LastAt,
    int Count,
    bool Fixed = false,
    string? Fix = null);

/// <summary>POST /api/agent/errors: at most 100 reports.</summary>
public sealed record AgentErrorBatch(IReadOnlyList<AgentErrorReport> Errors);

/// <summary>One reading of the agent's training dataset: one value per feature of the batch, in the batch's order.</summary>
public sealed record AgentReading(DateTimeOffset Ts, IReadOnlyList<double> Values);

/// <summary>
/// Readings the agent recorded for training (one every 10 seconds by default) since its last batch. Features in ordinal order of
/// their names. <paramref name="DeviceSampleCount"/>: readings the agent holds on the device for its own training.
/// </summary>
public sealed record AgentReadingBatch(IReadOnlyList<string> Features, IReadOnlyList<AgentReading> Readings, long DeviceSampleCount);

/// <summary>How many readings of a batch were new on the platform.</summary>
public sealed record TrainingReadingsAck(int Added);

/// <summary>The status a reported training run has on the platform (Received, Kept, Rejected, Failed, ...).</summary>
public sealed record TrainingRunAck(string Status);

/// <summary>What became of an automatic training on the device.</summary>
public static class AgentTrainingOutcomes
{
    /// <summary>The new model passed its test and is better than the one in use: the ONNX file is attached.</summary>
    public const string Candidate = "candidate";
    /// <summary>The model in use still fits as well; nothing is sent.</summary>
    public const string Kept = "kept";
    /// <summary>The new model failed its test.</summary>
    public const string Rejected = "rejected";
    /// <summary>The training failed.</summary>
    public const string Failed = "failed";
}

/// <summary>
/// One automatic training on the device. The newest readings were held out: <paramref name="FalseAlarmRate"/> is the share of them
/// the new model flagged at its own <paramref name="Threshold"/>, <paramref name="CurrentFalseAlarmRate"/> the same for the model the
/// device ran. <paramref name="ModelBase64"/> is the ONNX file of a <see cref="AgentTrainingOutcomes.Candidate"/>.
/// </summary>
public sealed record AgentTrainingRun(
    Guid RunId,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string Outcome,
    string Reason,
    IReadOnlyList<string> Features,
    int Samples,
    int TrainingSamples,
    int HoldoutSamples,
    int? Components = null,
    double? ExplainedVariance = null,
    double? Threshold = null,
    double? FalseAlarmRate = null,
    double? CurrentFalseAlarmRate = null,
    string? CurrentModelVersion = null,
    IReadOnlyDictionary<string, Manifest.FeatureBaseline>? Baseline = null,
    string? ModelBase64 = null);

// ---- telemetry

public sealed record FeatureStats(int Count, double Mean, double Std, double Min, double Max, IReadOnlyList<long> HistogramCounts);

public sealed record ErrorSample(string Code, string Message, int Count);

public sealed record AnomalySample(DateTimeOffset Ts, double Score);

/// <summary>
/// One aggregated inference window. BatchId is client-generated (UUIDv7) for idempotent upload. DataSource is the
/// <see cref="SensorSources"/> value of the samples in this window; a window changed by a fault switch counts as simulated.
/// </summary>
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
    IReadOnlyList<AnomalySample>? AnomalySamples,
    string? DataSource = null);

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

/// <summary>MessageId is set on MQTT only: the answer on the sync topic repeats it. Over HTTPS the response is the answer.</summary>
public sealed record InferenceTelemetryBatch(IReadOnlyList<InferenceWindow> Windows, Guid? MessageId = null);

/// <inheritdoc cref="InferenceTelemetryBatch"/>
public sealed record DeviceTelemetryBatch(IReadOnlyList<DeviceSample> Samples, Guid? MessageId = null);

/// <summary>202 response: every id the server now holds (new or already stored), and ids it will never accept (the agent drops them).</summary>
public sealed record TelemetryAck(IReadOnlyList<Guid> AcceptedIds, int Stored, int Duplicates, IReadOnlyList<Guid>? RejectedIds = null);

/// <summary>Answer to one upload over MQTT, on edge/{deviceCode}/sync. Without an acknowledgement nothing was stored and the device sends the items again.</summary>
public sealed record TelemetrySync(Guid MessageId, TelemetryAck? Ack, string? Error);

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
[JsonSerializable(typeof(TelemetrySync))]
[JsonSerializable(typeof(AgentErrorBatch))]
[JsonSerializable(typeof(AgentReadingBatch))]
[JsonSerializable(typeof(AgentTrainingRun))]
[JsonSerializable(typeof(TrainingReadingsAck))]
[JsonSerializable(typeof(TrainingRunAck))]
[JsonSerializable(typeof(SensorSample))]
[JsonSerializable(typeof(LocalInferLoadRequest))]
[JsonSerializable(typeof(LocalInferRequest))]
[JsonSerializable(typeof(LocalInferResponse))]
[JsonSerializable(typeof(Dictionary<string, double>))]
[JsonSerializable(typeof(JsonElement))]
public sealed partial class AgentJsonContext : JsonSerializerContext;
