using EdgeAI.Domain.Common;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Entities;

public class Notification : Entity
{
    /// <summary>Null = broadcast to all users.</summary>
    public Guid? UserId { get; set; }
    /// <summary>Organisation of the device or campaign concerned; null = platform-wide.</summary>
    public Guid? OrganisationId { get; set; }
    public required string Type { get; set; }
    public NotificationSeverity Severity { get; set; }
    public required string Title { get; set; }
    public required string Message { get; set; }
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public bool IsRead { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public User? User { get; set; }
}

public class AuditLog
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public ActorType ActorType { get; set; }
    public Guid? UserId { get; set; }
    public Guid? DeviceId { get; set; }
    /// <summary>Verb.noun such as deployment.start, model.sign, auth.login.</summary>
    public required string Action { get; set; }
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public AuditOutcome Outcome { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? RequestId { get; set; }
    /// <summary>JSON: request summary, before/after, reason. Never contains secrets.</summary>
    public string? Details { get; set; }

    public User? User { get; set; }
    public Device? Device { get; set; }
}

public class SystemConfiguration
{
    public required string Key { get; set; }
    public required string Value { get; set; }
    public ConfigValueType ValueType { get; set; }
    public string? Description { get; set; }
    /// <summary>When true, Value is a Vault path reference, never the secret itself.</summary>
    public bool IsSecretReference { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
