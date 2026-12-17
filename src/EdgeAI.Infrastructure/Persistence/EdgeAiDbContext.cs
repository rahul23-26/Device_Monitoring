using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace EdgeAI.Infrastructure.Persistence;

public class EdgeAiDbContext(DbContextOptions<EdgeAiDbContext> options) : DbContext(options), IEdgeAiDbContext
{
    // Identity
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    // Models (DOM-01)
    public DbSet<Model> Models => Set<Model>();
    public DbSet<ModelVersion> ModelVersions => Set<ModelVersion>();
    public DbSet<ModelPackage> ModelPackages => Set<ModelPackage>();
    public DbSet<ModelSignature> ModelSignatures => Set<ModelSignature>();
    public DbSet<DeviceModelCompatibility> DeviceModelCompatibilities => Set<DeviceModelCompatibility>();

    // Devices (DOM-03)
    public DbSet<DeviceClass> DeviceClasses => Set<DeviceClass>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceGroup> DeviceGroups => Set<DeviceGroup>();
    public DbSet<DeviceGroupMapping> DeviceGroupMappings => Set<DeviceGroupMapping>();
    public DbSet<DeviceCertificate> DeviceCertificates => Set<DeviceCertificate>();
    public DbSet<DeviceEnrollmentToken> DeviceEnrollmentTokens => Set<DeviceEnrollmentToken>();

    // Deployments (DOM-04)
    public DbSet<DeploymentCampaign> DeploymentCampaigns => Set<DeploymentCampaign>();
    public DbSet<DeploymentCampaignGroup> DeploymentCampaignGroups => Set<DeploymentCampaignGroup>();
    public DbSet<DeploymentTarget> DeploymentTargets => Set<DeploymentTarget>();
    public DbSet<DeploymentHistoryEntry> DeploymentHistory => Set<DeploymentHistoryEntry>();
    public DbSet<RollbackRecord> RollbackHistory => Set<RollbackRecord>();

    // Telemetry (DOM-05)
    public DbSet<InferenceTelemetry> InferenceTelemetry => Set<InferenceTelemetry>();
    public DbSet<DeviceTelemetry> DeviceTelemetry => Set<DeviceTelemetry>();
    public DbSet<ModelDriftMetric> ModelDriftMetrics => Set<ModelDriftMetric>();

    // Operations
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemConfiguration> SystemConfigurations => Set<SystemConfiguration>();

    public void ClearTracking() => ChangeTracker.Clear();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(EdgeAiDbContext).Assembly);

        // A column default must never replace a value the application set. EF treats the CLR default (0, false) as
        // "not set" and would store MaxErrorRate = 0 as 0.05; every such property is initialised in code instead.
        // The defaults stay in the schema for rows inserted by SQL scripts.
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties())
            .Where(p => p.FindAnnotation(RelationalAnnotationNames.DefaultValue) is not null && !p.IsConcurrencyToken))
        {
            property.ValueGenerated = ValueGenerated.Never;
        }
    }
}
