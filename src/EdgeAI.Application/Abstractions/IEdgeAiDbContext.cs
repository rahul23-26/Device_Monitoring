using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace EdgeAI.Application.Abstractions;

/// <summary>
/// Query/persistence abstraction over the EF Core context. Application services query through LINQ and never
/// see Npgsql or migrations; Infrastructure provides the implementation. Repositories are added only where a
/// query is reused across services (see Deployments and Telemetry in later phases).
/// </summary>
public interface IEdgeAiDbContext
{
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Model> Models { get; }
    DbSet<ModelVersion> ModelVersions { get; }
    DbSet<ModelPackage> ModelPackages { get; }
    DbSet<ModelSignature> ModelSignatures { get; }
    DbSet<DeviceModelCompatibility> DeviceModelCompatibilities { get; }
    DbSet<DeviceClass> DeviceClasses { get; }
    DbSet<Device> Devices { get; }
    DbSet<DeviceGroup> DeviceGroups { get; }
    DbSet<DeviceGroupMapping> DeviceGroupMappings { get; }
    DbSet<DeviceCertificate> DeviceCertificates { get; }
    DbSet<DeviceEnrollmentToken> DeviceEnrollmentTokens { get; }
    DbSet<DeploymentCampaign> DeploymentCampaigns { get; }
    DbSet<DeploymentCampaignGroup> DeploymentCampaignGroups { get; }
    DbSet<DeploymentTarget> DeploymentTargets { get; }
    DbSet<DeploymentHistoryEntry> DeploymentHistory { get; }
    DbSet<RollbackRecord> RollbackHistory { get; }
    DbSet<InferenceTelemetry> InferenceTelemetry { get; }
    DbSet<DeviceTelemetry> DeviceTelemetry { get; }
    DbSet<DeviceLatestTelemetry> DeviceLatestTelemetry { get; }
    DbSet<ModelDriftMetric> ModelDriftMetrics { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<SystemConfiguration> SystemConfigurations { get; }
    DbSet<Organisation> Organisations { get; }
    DbSet<ApprovalRequest> ApprovalRequests { get; }
    DbSet<AnomalyReview> AnomalyReviews { get; }
    DbSet<ModelEvaluation> ModelEvaluations { get; }
    DbSet<WebhookConnector> WebhookConnectors { get; }
    DbSet<WebhookDelivery> WebhookDeliveries { get; }
    DbSet<Document> Documents { get; }
    DbSet<AssistantRequest> AssistantRequests { get; }

    DatabaseFacade Database { get; }
    /// <summary>Detaches every tracked entity so the next query reads current rows (after a concurrency conflict or before a re-evaluation).</summary>
    void ClearTracking();
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
