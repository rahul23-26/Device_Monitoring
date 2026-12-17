using EdgeAI.Domain.Common;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Entities;

public class DeploymentCampaign : Entity
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    public Guid ModelVersionId { get; set; }
    public CampaignStatus Status { get; set; } = CampaignStatus.Draft;
    /// <summary>Share of targets in the canary wave; the spec demo uses 10.</summary>
    public int CanaryPercent { get; set; } = 10;
    /// <summary>How long canary telemetry is observed before promotion.</summary>
    public int HealthWindowSeconds { get; set; } = 60;
    /// <summary>Maximum failed/total inference ratio tolerated during the window (0..1).</summary>
    public decimal MaxErrorRate { get; set; } = 0.05m;
    public int MaxP95LatencyMs { get; set; } = 500;
    /// <summary>Minimum inference count on the new version before health can pass (avoids passing on silence).</summary>
    public int MinInferenceSamples { get; set; } = 20;
    public bool AutoRollback { get; set; } = true;
    /// <summary>Offline targets are still commanded when they reconnect within this grace; afterwards they are Skipped.</summary>
    public int OfflineGraceMinutes { get; set; } = 30;
    public DateTimeOffset? ScheduledAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CanaryStartedAt { get; set; }
    public DateTimeOffset? CanaryPassedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? FailureReason { get; set; }
    /// <summary>Null = not assigned to an organisation; visible to platform users only.</summary>
    public Guid? OrganisationId { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>Mapped to PostgreSQL xmin for optimistic concurrency.</summary>
    public uint RowVersion { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
    public ICollection<DeploymentCampaignGroup> Groups { get; } = [];
    public ICollection<DeploymentTarget> Targets { get; } = [];
    public ICollection<DeploymentHistoryEntry> History { get; } = [];
    public ICollection<RollbackRecord> Rollbacks { get; } = [];
}

public class DeploymentCampaignGroup
{
    public Guid CampaignId { get; set; }
    public Guid DeviceGroupId { get; set; }

    public DeploymentCampaign Campaign { get; set; } = null!;
    public DeviceGroup DeviceGroup { get; set; } = null!;
}

public class DeploymentTarget : Entity
{
    public Guid CampaignId { get; set; }
    public Guid DeviceId { get; set; }
    public DeploymentWave Wave { get; set; }
    /// <summary>What the device was running when the campaign started; the rollback destination.</summary>
    public Guid? PreviousVersionId { get; set; }
    public TargetStatus Status { get; set; } = TargetStatus.Pending;
    public string? LastError { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? NotifiedAt { get; set; }
    public DateTimeOffset? InstalledAt { get; set; }
    public DateTimeOffset? HealthyAt { get; set; }
    public DateTimeOffset? FailedAt { get; set; }
    public DateTimeOffset? RolledBackAt { get; set; }
    /// <summary>Latency of the post-install health-check inference reported by the agent.</summary>
    public int? HealthCheckLatencyMs { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public DeploymentCampaign Campaign { get; set; } = null!;
    public Device Device { get; set; } = null!;
    public ModelVersion? PreviousVersion { get; set; }
}

/// <summary>Spec table DeploymentHistory: append-only timeline of every campaign/target transition and evaluation.</summary>
public class DeploymentHistoryEntry
{
    public long Id { get; set; }
    public Guid CampaignId { get; set; }
    public Guid? TargetId { get; set; }
    public required string EventType { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    public ActorType ActorType { get; set; }
    public Guid? ActorId { get; set; }
    /// <summary>JSON details (reason, metrics, error).</summary>
    public string? Details { get; set; }
    public DateTimeOffset OccurredAt { get; set; }

    public DeploymentCampaign Campaign { get; set; } = null!;
    public DeploymentTarget? Target { get; set; }
}

/// <summary>Spec table RollbackHistory. Duration is the measured value for the 2-minute acceptance criterion.</summary>
public class RollbackRecord : Entity
{
    public Guid CampaignId { get; set; }
    public RollbackTrigger TriggerType { get; set; }
    public required string TriggerReason { get; set; }
    public Guid FromVersionId { get; set; }
    /// <summary>Null when targets had no previous version (fresh devices only uninstall).</summary>
    public Guid? ToVersionId { get; set; }
    public DateTimeOffset DetectedAt { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int? DurationMs { get; set; }
    public int DevicesTotal { get; set; }
    public int DevicesRolledBack { get; set; }
    public int DevicesFailed { get; set; }
    public RollbackStatus Status { get; set; } = RollbackStatus.InProgress;
    public Guid? InitiatedBy { get; set; }

    public DeploymentCampaign Campaign { get; set; } = null!;
    public ModelVersion FromVersion { get; set; } = null!;
    public ModelVersion? ToVersion { get; set; }
}
