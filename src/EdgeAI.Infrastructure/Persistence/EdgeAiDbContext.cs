using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Devices;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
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
    public DbSet<DeviceLatestTelemetry> DeviceLatestTelemetry => Set<DeviceLatestTelemetry>();
    public DbSet<ModelDriftMetric> ModelDriftMetrics => Set<ModelDriftMetric>();

    // Operations
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemConfiguration> SystemConfigurations => Set<SystemConfiguration>();

    // Common modules
    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<AnomalyReview> AnomalyReviews => Set<AnomalyReview>();
    public DbSet<ModelEvaluation> ModelEvaluations => Set<ModelEvaluation>();
    public DbSet<WebhookConnector> WebhookConnectors => Set<WebhookConnector>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<AssistantRequest> AssistantRequests => Set<AssistantRequest>();

    // Universal device registry, integration layer, model inspection
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectDevice> ProjectDevices => Set<ProjectDevice>();
    public DbSet<DeviceCategory> DeviceCategories => Set<DeviceCategory>();
    public DbSet<DeviceType> DeviceTypes => Set<DeviceType>();
    public DbSet<Manufacturer> Manufacturers => Set<Manufacturer>();
    public DbSet<DeviceRelationship> DeviceRelationships => Set<DeviceRelationship>();
    public DbSet<DeviceCapability> DeviceCapabilities => Set<DeviceCapability>();
    public DbSet<DeviceProtocol> DeviceProtocols => Set<DeviceProtocol>();
    public DbSet<DeviceAdapterConfiguration> DeviceAdapterConfigurations => Set<DeviceAdapterConfiguration>();
    public DbSet<DeviceConnection> DeviceConnections => Set<DeviceConnection>();
    public DbSet<Gateway> Gateways => Set<Gateway>();
    public DbSet<GatewaySyncRecord> GatewaySyncHistory => Set<GatewaySyncRecord>();
    public DbSet<DeviceReading> DeviceReadings => Set<DeviceReading>();
    public DbSet<DeviceHealthRecord> DeviceHealthHistory => Set<DeviceHealthRecord>();
    public DbSet<DeviceError> DeviceErrors => Set<DeviceError>();
    public DbSet<TrainingDataset> TrainingDatasets => Set<TrainingDataset>();
    public DbSet<TrainingReading> TrainingReadings => Set<TrainingReading>();
    public DbSet<TrainingRun> TrainingRuns => Set<TrainingRun>();
    public DbSet<AdapterError> AdapterErrors => Set<AdapterError>();
    public DbSet<ModelMetadata> ModelMetadata => Set<ModelMetadata>();
    public DbSet<ModelInput> ModelInputs => Set<ModelInput>();
    public DbSet<ModelOutput> ModelOutputs => Set<ModelOutput>();
    public DbSet<ModelValidationResult> ModelValidationResults => Set<ModelValidationResult>();
    public DbSet<ModelDeviceCompatibilityResult> ModelDeviceCompatibilityResults => Set<ModelDeviceCompatibilityResult>();
    public DbSet<DeviceInputMapping> DeviceInputMappings => Set<DeviceInputMapping>();

    /// <summary>
    /// Organisation of the signed-in user; null for platform users, devices and workers, who see everything.
    /// Contexts are pooled, so this is set each time one is handed out (see AddInfrastructure).
    /// </summary>
    public Guid? OrganisationId { get; set; }

    public void ClearTracking() => ChangeTracker.Clear();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(EdgeAiDbContext).Assembly);
        ApplyOrganisationFilters(modelBuilder);

        // A column default must never replace a value the application set. EF treats the CLR default (0, false) as
        // "not set" and would store MaxErrorRate = 0 as 0.05; every such property is initialised in code instead.
        // The defaults stay in the schema for rows inserted by SQL scripts.
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties())
            .Where(p => p.FindAnnotation(RelationalAnnotationNames.DefaultValue) is not null && !p.IsConcurrencyToken))
        {
            property.ValueGenerated = ValueGenerated.Never;
        }
    }

    /// <summary>Tenant isolation in one place: a query cannot forget it. Telemetry is reached through its device, which is filtered.</summary>
    private void ApplyOrganisationFilters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(b =>
        {
            b.HasOne(x => x.Organisation).WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => OrganisationId == null || x.OrganisationId == OrganisationId);
        });
        modelBuilder.Entity<Device>(b =>
        {
            b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(DeviceFilters.Organisation, x => OrganisationId == null || x.OrganisationId == OrganisationId);
            // Decommissioned devices keep their row and history but are out of every count, list and rollout unless a query asks for them.
            b.HasQueryFilter(DeviceFilters.InService, x => x.Status != DeviceStatus.Decommissioned);
        });
        modelBuilder.Entity<DeviceGroup>(b =>
        {
            b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => OrganisationId == null || x.OrganisationId == OrganisationId);
        });
        modelBuilder.Entity<DeviceEnrollmentToken>(b =>
        {
            b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => OrganisationId == null || x.OrganisationId == OrganisationId);
        });
        modelBuilder.Entity<DeploymentCampaign>(b =>
        {
            b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => OrganisationId == null || x.OrganisationId == OrganisationId);
        });
        modelBuilder.Entity<Notification>(b =>
        {
            b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => OrganisationId == null || x.OrganisationId == null || x.OrganisationId == OrganisationId);
        });
        modelBuilder.Entity<AuditLog>().HasQueryFilter(x => OrganisationId == null || (x.User != null && x.User.OrganisationId == OrganisationId) || (x.Device != null && x.Device.OrganisationId == OrganisationId));
        modelBuilder.Entity<Organisation>().HasQueryFilter(x => OrganisationId == null || x.Id == OrganisationId);
        modelBuilder.Entity<ApprovalRequest>().HasQueryFilter(x => OrganisationId == null || x.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceCertificate>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<AnomalyReview>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        // Training follows its device; a shared model may combine several organisations' devices, so only platform users see it. Readings are
        // reached through their dataset.
        modelBuilder.Entity<TrainingDataset>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<TrainingRun>().HasQueryFilter(x => OrganisationId == null || (x.Device != null && x.Device.OrganisationId == OrganisationId));
        modelBuilder.Entity<DeploymentTarget>().HasQueryFilter(x => OrganisationId == null || x.Campaign.OrganisationId == OrganisationId);
        modelBuilder.Entity<RollbackRecord>().HasQueryFilter(x => OrganisationId == null || x.Campaign.OrganisationId == OrganisationId);

        // Registry: a project belongs to an organisation; everything about a device follows the device.
        modelBuilder.Entity<Project>(b =>
        {
            b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => OrganisationId == null || x.OrganisationId == OrganisationId);
        });
        modelBuilder.Entity<ProjectDevice>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceRelationship>().HasQueryFilter(x => OrganisationId == null || x.Child.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceCapability>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceProtocol>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceAdapterConfiguration>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceConnection>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<Gateway>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<GatewaySyncRecord>().HasQueryFilter(x => OrganisationId == null || x.Gateway.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceReading>().HasQueryFilter(x => OrganisationId == null || x.SourceDevice.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceHealthRecord>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceError>().HasQueryFilter(x => OrganisationId == null || (x.Device != null && x.Device.OrganisationId == OrganisationId));
        modelBuilder.Entity<AdapterError>().HasQueryFilter(x => OrganisationId == null || (x.Device != null && x.Device.OrganisationId == OrganisationId));
        modelBuilder.Entity<ModelDeviceCompatibilityResult>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
        modelBuilder.Entity<DeviceInputMapping>().HasQueryFilter(x => OrganisationId == null || x.Device.OrganisationId == OrganisationId);
    }
}
