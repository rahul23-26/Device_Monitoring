using EdgeAI.Domain.Common;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Entities;

/// <summary>
/// A tenant. Users, devices, groups and campaigns of an organisation are visible to that organisation and to
/// platform users (users without an organisation). The model registry is shared by all organisations.
/// </summary>
public class Organisation : Entity
{
    /// <summary>Short stable code, e.g. PLANT-WEST.</summary>
    public required string Code { get; set; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Maker-checker record: one person asks, a different person with the approval permission decides.</summary>
public class ApprovalRequest : Entity
{
    /// <summary>What will be allowed, e.g. deployment.start.</summary>
    public required string Action { get; set; }
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    /// <summary>What the approver sees and what the approval covers; a later change of the entity withdraws the request.</summary>
    public required string Summary { get; set; }
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;
    public Guid RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public string? RequestComment { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionComment { get; set; }
    public Guid? OrganisationId { get; set; }
    /// <summary>Mapped to PostgreSQL xmin: two approvers cannot both decide.</summary>
    public uint RowVersion { get; set; }

    public User RequestedByUser { get; set; } = null!;
    public User? DecidedByUser { get; set; }
}

/// <summary>An anomaly window that a person judges. The answers measure how often the model is right and become labelled data.</summary>
public class AnomalyReview : Entity
{
    public Guid DeviceId { get; set; }
    public Guid ModelVersionId { get; set; }
    public DateTimeOffset WindowStart { get; set; }
    public DateTimeOffset WindowEnd { get; set; }
    public int InferenceCount { get; set; }
    public int AnomalyCount { get; set; }
    public double? MaxScore { get; set; }
    public ReviewStatus Status { get; set; } = ReviewStatus.Open;
    public string? Note { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Device Device { get; set; } = null!;
    public ModelVersion ModelVersion { get; set; } = null!;
    public User? ReviewedByUser { get; set; }
}

/// <summary>Result of running a model version on the platform against generated test data.</summary>
public class ModelEvaluation : Entity
{
    public Guid ModelVersionId { get; set; }
    public required string Dataset { get; set; }
    public int SampleCount { get; set; }
    public bool Passed { get; set; }
    /// <summary>JSON <c>EvaluationMetrics</c>.</summary>
    public required string Metrics { get; set; }
    /// <summary>JSON list of the checks with their limits and results.</summary>
    public required string Checks { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public ModelVersion ModelVersion { get; set; } = null!;
}

/// <summary>Outgoing HTTPS webhook. The signing secret is derived from the platform key and never stored.</summary>
public class WebhookConnector : Entity
{
    public required string Name { get; set; }
    public required string Url { get; set; }
    /// <summary>Notification types to send, e.g. deployment.rolled_back; "*" sends all.</summary>
    public required IList<string> Events { get; set; }
    public bool IsEnabled { get; set; } = true;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Outbox row: written with the notification, delivered by a worker, retried with growing pauses.</summary>
public class WebhookDelivery : Entity
{
    public Guid ConnectorId { get; set; }
    public required string EventType { get; set; }
    public required string Payload { get; set; }
    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;
    public int Attempts { get; set; }
    public int? ResponseCode { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }

    public WebhookConnector Connector { get; set; } = null!;
}

/// <summary>A file kept with a model, device or campaign: model card, test evidence, installation photo.</summary>
public class Document : Entity
{
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public required string ChecksumSha256 { get; set; }
    public required string ObjectKey { get; set; }
    public string? Description { get; set; }
    public Guid UploadedBy { get; set; }
    public DateTimeOffset UploadedAt { get; set; }

    public User UploadedByUser { get; set; } = null!;
}

/// <summary>One question put to the language model by the AI assistant: what was asked, the answer and what it cost.</summary>
public class AssistantRequest : Entity
{
    /// <summary>campaign_explanation, version_review or fleet_briefing.</summary>
    public required string Kind { get; set; }
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public required string Language { get; set; }
    public required string Model { get; set; }
    /// <summary>JSON <c>AssistantAnswerDto</c> without the usage fields.</summary>
    public required string Answer { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public decimal CostUsd { get; set; }
    public int DurationMs { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
