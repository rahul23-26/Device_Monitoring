using EdgeAI.Domain.Common;

namespace EdgeAI.Domain.Entities;

/// <summary>How the platform reaches a device. Stored as the code of the requirements (NATIVE_EDGE_AGENT, ...).</summary>
public enum DeviceIntegrationMode
{
    NativeEdgeAgent,
    ProtocolConnectedDevice,
    ExternalAdapterDevice,
}

/// <summary>Where a capability value comes from. Only a discovered or administrator value is trusted for compatibility.</summary>
public enum CapabilitySource
{
    Discovered,
    Manufacturer,
    Administrator,
    Unverified,
}

public enum DeviceRelationshipType
{
    /// <summary>The parent is the gateway that collects the child's data and runs models for it.</summary>
    Gateway,
    /// <summary>The child is a part of the parent (a sensor on a machine, a validator in a gate).</summary>
    PartOf,
}

/// <summary>A customer project or deployment. Devices, policies and monitoring are seen per project.</summary>
public class Project : Entity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? Customer { get; set; }
    public string? Description { get; set; }
    /// <summary>Null = a platform project, visible to platform users only.</summary>
    public Guid? OrganisationId { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>JSON: limits that replace the platform's health limits for this project.</summary>
    public string HealthPolicy { get; set; } = "{}";
    /// <summary>JSON: rollout rules of this project (canary share, approval).</summary>
    public string DeploymentPolicy { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<ProjectDevice> Devices { get; } = [];
}

/// <summary>A device in a project, with the site and place it has there. A device may be in several projects.</summary>
public class ProjectDevice
{
    public Guid ProjectId { get; set; }
    public Guid DeviceId { get; set; }
    public string? Site { get; set; }
    public string? Location { get; set; }
    public DateTimeOffset AddedAt { get; set; }

    public Project Project { get; set; } = null!;
    public Device Device { get; set; } = null!;
}

public class DeviceCategory : Entity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<DeviceType> Types { get; } = [];
}

public class DeviceType : Entity
{
    public Guid CategoryId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    /// <summary>The mode proposed when a device of this type is registered; the device itself decides.</summary>
    public DeviceIntegrationMode DefaultIntegrationMode { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;

    public DeviceCategory Category { get; set; } = null!;
}

public class Manufacturer : Entity
{
    public required string Name { get; set; }
    public string? Website { get; set; }
    public string? Notes { get; set; }
}

public class DeviceRelationship : Entity
{
    public Guid ParentDeviceId { get; set; }
    public Guid ChildDeviceId { get; set; }
    public DeviceRelationshipType Type { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Device Parent { get; set; } = null!;
    public Device Child { get; set; } = null!;
}

/// <summary>One known fact about a device (architecture, memory_mb, onnxruntime_version, ...), with where it comes from and when.</summary>
public class DeviceCapability : Entity
{
    public Guid DeviceId { get; set; }
    public required string Name { get; set; }
    public required string Value { get; set; }
    public CapabilitySource Source { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? RecordedBy { get; set; }

    public Device Device { get; set; } = null!;
}

public class DeviceProtocol
{
    public Guid DeviceId { get; set; }
    public required string Protocol { get; set; }
    public CapabilitySource Source { get; set; }
    public DateTimeOffset RecordedAt { get; set; }

    public Device Device { get; set; } = null!;
}

/// <summary>How a device that does not run the agent is read: which adapter, with which settings, by whom.</summary>
public class DeviceAdapterConfiguration : Entity
{
    public Guid DeviceId { get; set; }
    public required string AdapterKey { get; set; }
    /// <summary>JSON settings of the adapter. Never a password or key: those are named here and kept in the secret store.</summary>
    public string Settings { get; set; } = "{}";
    public int PollIntervalSeconds { get; set; } = 10;
    public bool Enabled { get; set; }
    /// <summary>Keep the unchanged payload of each read, if the adapter has one.</summary>
    public bool KeepOriginalPayload { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Device Device { get; set; } = null!;
}

/// <summary>State of the connection to a device, written by whoever runs its adapter. Values never observed stay null.</summary>
public class DeviceConnection : Entity
{
    public Guid DeviceId { get; set; }
    public required string AdapterKey { get; set; }
    /// <summary>The gateway that holds the connection; null when the platform itself reads the device.</summary>
    public Guid? GatewayDeviceId { get; set; }
    public required string State { get; set; }
    public DateTimeOffset? ConnectedSince { get; set; }
    public DateTimeOffset? LastReadingAt { get; set; }
    public DateTimeOffset? LastErrorAt { get; set; }
    public string? LastErrorCode { get; set; }
    public long Reconnects { get; set; }
    public long ReadErrors { get; set; }
    public long Timeouts { get; set; }
    public long SamplingGaps { get; set; }
    public long ReadingsPublished { get; set; }
    public long BadReadings { get; set; }
    /// <summary>JSON: what the adapter reports about the connection in its own terms.</summary>
    public string Diagnostics { get; set; } = "{}";
    public DateTimeOffset UpdatedAt { get; set; }

    public Device Device { get; set; } = null!;
}

/// <summary>What only a gateway has: the devices behind it and the state of its own services.</summary>
public class Gateway
{
    public Guid DeviceId { get; set; }
    public int? ConnectedDeviceCount { get; set; }
    public string? MqttStatus { get; set; }
    public string? ModelRuntimeStatus { get; set; }
    public long? BufferedItems { get; set; }
    public DateTimeOffset? LastSyncAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Device Device { get; set; } = null!;
}

public class GatewaySyncRecord : Entity
{
    public Guid GatewayDeviceId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public long ItemsSent { get; set; }
    public long ItemsPending { get; set; }
    public required string Status { get; set; }
    public string? Detail { get; set; }

    public Device Gateway { get; set; } = null!;
}

/// <summary>One value in the canonical telemetry envelope. The value column that matches the data type is set; a failed read has none.</summary>
public class DeviceReading
{
    public Guid EventId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid SourceDeviceId { get; set; }
    public Guid? GatewayId { get; set; }
    public string? DeviceCategory { get; set; }
    public string? DeviceType { get; set; }
    public required string Protocol { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public required string MetricName { get; set; }
    public double? NumberValue { get; set; }
    public bool? BooleanValue { get; set; }
    public string? TextValue { get; set; }
    public string? Unit { get; set; }
    public required string DataType { get; set; }
    public required string Quality { get; set; }
    public string? QualityDetail { get; set; }
    public string? OriginalPayloadReference { get; set; }
    public int SchemaVersion { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }

    public Device SourceDevice { get; set; } = null!;
}

public class DeviceHealthRecord : Entity
{
    public Guid DeviceId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public required string Health { get; set; }
    /// <summary>JSON: only the measurements this kind of device really delivered.</summary>
    public string Metrics { get; set; } = "{}";
    public string? Detail { get; set; }

    public Device Device { get; set; } = null!;
}

/// <summary>The common error structure. <see cref="OriginalError"/> keeps the device's or library's own words.</summary>
public abstract class PlatformError : Entity
{
    public Guid? ProjectId { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid? GatewayId { get; set; }
    public Guid? ModelId { get; set; }
    public Guid? DeploymentId { get; set; }
    public required string Component { get; set; }
    public required string Category { get; set; }
    public required string Severity { get; set; }
    public required string ErrorCode { get; set; }
    public required string OriginalError { get; set; }
    public required string Message { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public required string CorrelationId { get; set; }
    public string Resolution { get; set; } = "Open";
    public Guid? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    /// <summary>The same error (device, component, code) while still open is counted here instead of filling the table.</summary>
    public long Occurrences { get; set; } = 1;
    public DateTimeOffset LastOccurredAt { get; set; }

    public Device? Device { get; set; }
}

/// <summary>An error of a device or of the runtime on it.</summary>
public class DeviceError : PlatformError
{
}

/// <summary>An error of an integration adapter: connection, protocol, settings.</summary>
public class AdapterError : PlatformError
{
    public required string AdapterKey { get; set; }
}

/// <summary>What the ONNX file of a model version contains, read from the file at upload.</summary>
public class ModelMetadata
{
    public Guid ModelVersionId { get; set; }
    public long IrVersion { get; set; }
    public string? ProducerName { get; set; }
    public string? ProducerVersion { get; set; }
    public string? Domain { get; set; }
    public string? GraphName { get; set; }
    public string? Description { get; set; }
    /// <summary>JSON array of { domain, version }.</summary>
    public string Opsets { get; set; } = "[]";
    /// <summary>JSON array of { domain, type, count }.</summary>
    public string Operators { get; set; } = "[]";
    public int NodeCount { get; set; }
    public int InitializerCount { get; set; }
    public long InitializerElements { get; set; }
    /// <summary>JSON array of file names the model needs next to it.</summary>
    public string ExternalFiles { get; set; } = "[]";
    /// <summary>JSON object: metadata_props of the model.</summary>
    public string Properties { get; set; } = "{}";
    public DateTimeOffset ExtractedAt { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
}

public abstract class ModelTensor : Entity
{
    public Guid ModelVersionId { get; set; }
    public int Ordinal { get; set; }
    public required string Name { get; set; }
    public required string ElementType { get; set; }
    /// <summary>JSON array of dimensions (number, symbol or null); JSON null when the model declares no shape.</summary>
    public string? Shape { get; set; }
    public required string Kind { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
}

public class ModelInput : ModelTensor
{
}

public class ModelOutput : ModelTensor
{
}

public class ModelValidationResult : Entity
{
    public Guid ModelVersionId { get; set; }
    public required string CheckName { get; set; }
    public required string Outcome { get; set; }
    public required string Detail { get; set; }
    public DateTimeOffset ValidatedAt { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
}

/// <summary>Result of the compatibility engine for one model version and one device, with every reason.</summary>
public class ModelDeviceCompatibilityResult : Entity
{
    public Guid ModelVersionId { get; set; }
    public Guid DeviceId { get; set; }
    public required string Result { get; set; }
    public required string ExecutionPath { get; set; }
    public Guid? ExecutionDeviceId { get; set; }
    /// <summary>JSON array of { check, outcome, reason }.</summary>
    public string Checks { get; set; } = "[]";
    public DateTimeOffset EvaluatedAt { get; set; }
    public Guid? EvaluatedBy { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
    public Device Device { get; set; } = null!;
}

/// <summary>How the readings of one device become one input of one model: which metric goes where, with scaling, unit and limits.</summary>
public class DeviceInputMapping : Entity
{
    public Guid DeviceId { get; set; }
    public Guid ModelId { get; set; }
    /// <summary>Name of the model input this mapping fills.</summary>
    public required string ModelInput { get; set; }
    /// <summary>JSON array, in the order of the tensor: { metric, scale, offset, unit, minimum, maximum }.</summary>
    public string Fields { get; set; } = "[]";
    /// <summary>A reading older than this is not used.</summary>
    public int MaxAgeSeconds { get; set; } = 60;
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Device Device { get; set; } = null!;
    public Model Model { get; set; } = null!;
}
