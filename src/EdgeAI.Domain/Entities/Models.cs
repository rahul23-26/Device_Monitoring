using EdgeAI.Domain.Common;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Entities;

/// <summary>Spec table ModelRegistry.</summary>
public class Model : Entity
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    /// <summary>Free-form task type, e.g. anomaly-detection, classification.</summary>
    public required string TaskType { get; set; }
    public ModelStatus Status { get; set; } = ModelStatus.Active;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<ModelVersion> Versions { get; } = [];
}

public class ModelVersion : Entity
{
    public Guid ModelId { get; set; }
    /// <summary>Semantic version string, unique per model.</summary>
    public required string Version { get; set; }
    public ModelFormat Format { get; set; }
    /// <summary>JSON array of {name, dtype, shape[]}.</summary>
    public required string InputSpec { get; set; }
    public required string OutputSpec { get; set; }
    /// <summary>JSON per-feature baseline statistics used for drift (PSI). Null until provided.</summary>
    public string? BaselineStats { get; set; }
    public required string FileObjectKey { get; set; }
    public required string OriginalFileName { get; set; }
    public long FileSizeBytes { get; set; }
    /// <summary>Lower-case hex SHA-256 of the raw model file.</summary>
    public required string ChecksumSha256 { get; set; }
    public ModelVersionStatus Status { get; set; } = ModelVersionStatus.Uploaded;
    public string? ReleaseNotes { get; set; }
    /// <summary>The anomaly threshold the model was tested with; travels in the signed manifest and replaces the device setting while the model runs. Null: the device setting applies.</summary>
    public double? AnomalyThreshold { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }

    public Model Model { get; set; } = null!;
    public ICollection<ModelPackage> Packages { get; } = [];
    public ICollection<DeviceModelCompatibility> CompatibleClasses { get; } = [];
}

public class ModelPackage : Entity
{
    public Guid ModelVersionId { get; set; }
    public required string PackageObjectKey { get; set; }
    /// <summary>The manifest JSON exactly as signed (byte-for-byte, stored as jsonb for querying; signature is over ManifestSha256).</summary>
    public required string Manifest { get; set; }
    public required string ManifestSha256 { get; set; }
    public required string PackageSha256 { get; set; }
    public long SizeBytes { get; set; }
    /// <summary>Only one current package per version (partial unique index).</summary>
    public bool IsCurrent { get; set; } = true;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
    public ICollection<ModelSignature> Signatures { get; } = [];
}

public class ModelSignature : Entity
{
    public Guid PackageId { get; set; }
    public required string Algorithm { get; set; }
    public required string KeyId { get; set; }
    public required string SignatureBase64 { get; set; }
    public Guid SignedBy { get; set; }
    public DateTimeOffset SignedAt { get; set; }
    public SignatureVerificationStatus VerificationStatus { get; set; } = SignatureVerificationStatus.Pending;
    public Guid? VerifiedBy { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? VerificationDetail { get; set; }

    public ModelPackage Package { get; set; } = null!;
}

/// <summary>Composite: which device classes a model version may be deployed to.</summary>
public class DeviceModelCompatibility
{
    public Guid ModelVersionId { get; set; }
    public Guid DeviceClassId { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
    public DeviceClass DeviceClass { get; set; } = null!;
}
