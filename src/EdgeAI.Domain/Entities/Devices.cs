using EdgeAI.Domain.Common;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Entities;

public class DeviceClass : Entity
{
    /// <summary>Stable code, e.g. GATEWAY_X64, GATEWAY_ARM64.</summary>
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string Architecture { get; set; }
    /// <summary>Formats this class can execute (ONNX in-process; TFLITE needs the local Python runtime).</summary>
    public required IList<ModelFormat> SupportedFormats { get; set; }
    public int MinMemoryMb { get; set; }
    public bool SupportsLocalPythonRuntime { get; set; }
    public string? Description { get; set; }

    public ICollection<Device> Devices { get; } = [];
}

/// <summary>Spec table DeviceRegistry.</summary>
public class Device : Entity
{
    /// <summary>Hardware/serial identifier supplied at enrolment; also the certificate CN.</summary>
    public required string DeviceCode { get; set; }
    public required string Name { get; set; }
    public Guid DeviceClassId { get; set; }
    public string? Location { get; set; }
    /// <summary>Null = not assigned to an organisation; visible to platform users only.</summary>
    public Guid? OrganisationId { get; set; }
    public DeviceStatus Status { get; set; } = DeviceStatus.Offline;
    public DeviceHealth Health { get; set; } = DeviceHealth.Unknown;
    /// <summary>Any sign of life: heartbeat, upload, command request or broker session.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    /// <summary>Reported by the agent with every heartbeat.</summary>
    public DeviceDataSource DataSource { get; set; } = DeviceDataSource.Unknown;
    /// <summary>A fault switch of the demonstration is changing this device's data.</summary>
    public bool TestFaults { get; set; }
    public string? AgentVersion { get; set; }
    public string? OsVersion { get; set; }
    public string? IpAddress { get; set; }
    /// <summary>Network name the agent reported at registration.</summary>
    public string? Hostname { get; set; }
    /// <summary>Project or line the device serves; free text set by an administrator.</summary>
    public string? Project { get; set; }
    /// <summary>Set with <see cref="DeviceStatus.Decommissioned"/>; the row and its history stay.</summary>
    public DateTimeOffset? DecommissionedAt { get; set; }
    public Guid? CurrentModelVersionId { get; set; }
    /// <summary>JSON agent configuration pushed via ConfigCommand.</summary>
    public string Configuration { get; set; } = "{}";
    /// <summary>JSON hardware facts reported at enrolment (cpu, memory, disk, arch).</summary>
    public string HardwareInfo { get; set; } = "{}";
    public DateTimeOffset RegisteredAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    // Universal registry. Every field below is null until somebody or something supplies it.
    public Guid? DeviceTypeId { get; set; }
    public Guid? ManufacturerId { get; set; }
    public string? ModelNumber { get; set; }
    public string? SerialNumber { get; set; }
    public string? FirmwareVersion { get; set; }
    /// <summary>Devices enrolled by the agent run it; all others are registered with their mode.</summary>
    public DeviceIntegrationMode IntegrationMode { get; set; } = DeviceIntegrationMode.NativeEdgeAgent;
    /// <summary>Ethernet, Wi-Fi, cellular, serial, ... as entered.</summary>
    public string? ConnectionType { get; set; }

    public DeviceType? DeviceType { get; set; }
    public Manufacturer? Manufacturer { get; set; }
    public DeviceClass DeviceClass { get; set; } = null!;
    public ModelVersion? CurrentModelVersion { get; set; }
    public ICollection<DeviceGroupMapping> GroupMappings { get; } = [];
    public ICollection<DeviceCertificate> Certificates { get; } = [];
}

public class DeviceGroup : Entity
{
    public required string Name { get; set; }
    /// <summary>Null = not assigned to an organisation; visible to platform users only.</summary>
    public Guid? OrganisationId { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<DeviceGroupMapping> DeviceMappings { get; } = [];
}

public class DeviceGroupMapping
{
    public Guid DeviceId { get; set; }
    public Guid GroupId { get; set; }
    public DateTimeOffset AddedAt { get; set; }

    public Device Device { get; set; } = null!;
    public DeviceGroup Group { get; set; } = null!;
}

public class DeviceCertificate : Entity
{
    public Guid DeviceId { get; set; }
    public required string SerialNumber { get; set; }
    public required string ThumbprintSha256 { get; set; }
    public required string Subject { get; set; }
    public DateTimeOffset NotBefore { get; set; }
    public DateTimeOffset NotAfter { get; set; }
    public CertificateStatus Status { get; set; } = CertificateStatus.Active;
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevocationReason { get; set; }

    public Device Device { get; set; } = null!;
}

/// <summary>One-time, expiring, hashed enrolment token bound to a device class and optionally a group.</summary>
public class DeviceEnrollmentToken : Entity
{
    public required string TokenHash { get; set; }
    public Guid DeviceClassId { get; set; }
    public Guid? DeviceGroupId { get; set; }
    /// <summary>Organisation the new device will belong to.</summary>
    public Guid? OrganisationId { get; set; }
    public string? Description { get; set; }
    /// <summary>When set, the token registers only the device an administrator created with this code (status Registered).</summary>
    public string? DeviceCode { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public Guid? UsedByDeviceId { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public DeviceClass DeviceClass { get; set; } = null!;
    public DeviceGroup? DeviceGroup { get; set; }

    public bool IsUsable(DateTimeOffset now) => UsedAt is null && RevokedAt is null && ExpiresAt > now;
}
