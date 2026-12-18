namespace EdgeAI.Domain.Enums;

public enum ModelFormat
{
    Onnx,
    Tflite,
}

public enum ModelStatus
{
    Active,
    Archived,
}

/// <summary>Lifecycle of a model version: Uploaded → Packaged → Signed → Verified → Released → Deprecated | Revoked.</summary>
public enum ModelVersionStatus
{
    Uploaded,
    Packaged,
    Signed,
    Verified,
    Released,
    Deprecated,
    Revoked,
}

public enum SignatureVerificationStatus
{
    Pending,
    Verified,
    Failed,
}

/// <summary>What the device says its model runs on. Only System and Mqtt are real data.</summary>
public enum DeviceDataSource
{
    /// <summary>Not reported yet, or an agent older than 0.2.</summary>
    Unknown,
    System,
    Mqtt,
    Simulated,
}

/// <summary>
/// Lifecycle: Registered (created by an administrator, no agent yet) → Provisioning (agent holds its certificate, no
/// heartbeat yet) → Online ⇄ Offline, with Maintenance, DeploymentInProgress and Error (online but unhealthy) on the way;
/// Decommissioned at the end (certificates revoked, history kept). Degraded is a <see cref="DeviceHealth"/>, not a status.
/// Stored as text: new values are appended, never renumbered.
/// </summary>
public enum DeviceStatus
{
    Online,
    Offline,
    Maintenance,
    DeploymentInProgress,
    Error,
    Registered,
    Provisioning,
    Decommissioned,
}

public enum DeviceHealth
{
    Unknown,
    Healthy,
    Degraded,
    Unhealthy,
}

public enum CertificateStatus
{
    Active,
    Revoked,
    Expired,
}

/// <summary>
/// Spec statuses: Draft, Scheduled, InProgress, Canary, Successful, Failed, RollingBack, RolledBack.
/// Cancelled and Paused are operational additions exposed by the cancel/pause APIs.
/// </summary>
public enum CampaignStatus
{
    Draft,
    Scheduled,
    InProgress,
    Canary,
    Successful,
    Failed,
    RollingBack,
    RolledBack,
    Cancelled,
    Paused,
}

public enum DeploymentWave
{
    Canary,
    Full,
}

public enum TargetStatus
{
    Pending,
    Notified,
    Downloading,
    Verifying,
    Installing,
    Installed,
    Healthy,
    Failed,
    RolledBack,
    Skipped,
}

public enum RollbackTrigger
{
    Auto,
    Manual,
}

public enum RollbackStatus
{
    InProgress,
    Completed,
    PartiallyCompleted,
    Failed,
}

public enum ActorType
{
    User,
    Device,
    System,
}

public enum AuditOutcome
{
    Success,
    Denied,
    Failed,
}

public enum NotificationSeverity
{
    Info,
    Warning,
    Critical,
}

public enum DriftLevel
{
    None,
    Warning,
    Critical,
}

public enum ConfigValueType
{
    String,
    Integer,
    Decimal,
    Boolean,
    Json,
}

public enum ApprovalStatus
{
    Pending,
    Approved,
    Rejected,
    /// <summary>Taken back, or overtaken by a change of the entity it covered.</summary>
    Withdrawn,
}

public enum ReviewStatus
{
    Open,
    /// <summary>The equipment really had a problem.</summary>
    Confirmed,
    FalseAlarm,
}

public enum DeliveryStatus
{
    Pending,
    Delivered,
    Failed,
}
