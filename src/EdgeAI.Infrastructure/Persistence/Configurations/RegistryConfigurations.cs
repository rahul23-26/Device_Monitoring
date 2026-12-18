using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> b)
    {
        b.ToTable("projects");
        b.HasUuidKey();
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Customer).HasMaxLength(128);
        b.Property(x => x.Description).HasMaxLength(512);
        b.Property(x => x.IsActive).HasDefaultValue(true);
        b.Property(x => x.HealthPolicy).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'{}'::jsonb").IsRequired();
        b.Property(x => x.DeploymentPolicy).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'{}'::jsonb").IsRequired();
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => x.OrganisationId);
    }
}

internal sealed class ProjectDeviceConfiguration : IEntityTypeConfiguration<ProjectDevice>
{
    public void Configure(EntityTypeBuilder<ProjectDevice> b)
    {
        b.ToTable("project_devices");
        b.HasKey(x => new { x.ProjectId, x.DeviceId });
        b.Property(x => x.Site).HasMaxLength(128);
        b.Property(x => x.Location).HasMaxLength(256);
        b.Property(x => x.AddedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Project).WithMany(p => p.Devices).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.DeviceId);
    }
}

internal sealed class DeviceCategoryConfiguration : IEntityTypeConfiguration<DeviceCategory>
{
    public void Configure(EntityTypeBuilder<DeviceCategory> b)
    {
        b.ToTable("device_categories");
        b.HasUuidKey();
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(512);
        b.Property(x => x.IsActive).HasDefaultValue(true);
        b.HasIndex(x => x.Code).IsUnique();
    }
}

internal sealed class DeviceTypeConfiguration : IEntityTypeConfiguration<DeviceType>
{
    public void Configure(EntityTypeBuilder<DeviceType> b)
    {
        b.ToTable("device_types");
        b.HasUuidKey();
        b.Property(x => x.Code).HasMaxLength(48).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.DefaultIntegrationMode).AsText();
        b.Property(x => x.Description).HasMaxLength(512);
        b.Property(x => x.IsActive).HasDefaultValue(true);
        b.HasOne(x => x.Category).WithMany(c => c.Types).HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => x.CategoryId);
    }
}

internal sealed class ManufacturerConfiguration : IEntityTypeConfiguration<Manufacturer>
{
    public void Configure(EntityTypeBuilder<Manufacturer> b)
    {
        b.ToTable("manufacturers");
        b.HasUuidKey();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Website).HasMaxLength(256);
        b.Property(x => x.Notes).HasMaxLength(512);
        b.HasIndex(x => x.Name).IsUnique();
    }
}

internal sealed class DeviceRegistryColumnsConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> b)
    {
        b.Property(x => x.ModelNumber).HasMaxLength(128);
        b.Property(x => x.SerialNumber).HasMaxLength(128);
        b.Property(x => x.FirmwareVersion).HasMaxLength(64);
        b.Property(x => x.ConnectionType).HasMaxLength(48);
        b.Property(x => x.IntegrationMode).AsText().HasDefaultValue(DeviceIntegrationMode.NativeEdgeAgent);
        b.HasOne(x => x.DeviceType).WithMany().HasForeignKey(x => x.DeviceTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.Manufacturer).WithMany().HasForeignKey(x => x.ManufacturerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.DeviceTypeId);
        b.HasIndex(x => x.IntegrationMode);
    }
}

internal sealed class DeviceRelationshipConfiguration : IEntityTypeConfiguration<DeviceRelationship>
{
    public void Configure(EntityTypeBuilder<DeviceRelationship> b)
    {
        b.ToTable("device_relationships", t => t.HasCheckConstraint("ck_device_relationships_not_itself", "parent_device_id <> child_device_id"));
        b.HasUuidKey();
        b.Property(x => x.Type).AsText();
        b.Property(x => x.Notes).HasMaxLength(256);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentDeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Child).WithMany().HasForeignKey(x => x.ChildDeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.ChildDeviceId, x.ParentDeviceId, x.Type }).IsUnique();
        // A device is read by one gateway at a time.
        b.HasIndex(x => x.ChildDeviceId).IsUnique().HasFilter("type = 'Gateway'").HasDatabaseName("ux_device_relationships_one_gateway");
        b.HasIndex(x => x.ParentDeviceId);
    }
}

internal sealed class DeviceCapabilityConfiguration : IEntityTypeConfiguration<DeviceCapability>
{
    public void Configure(EntityTypeBuilder<DeviceCapability> b)
    {
        b.ToTable("device_capabilities");
        b.HasUuidKey();
        b.Property(x => x.Name).HasMaxLength(64).IsRequired();
        b.Property(x => x.Value).HasMaxLength(1024).IsRequired();
        b.Property(x => x.Source).AsText();
        b.Property(x => x.RecordedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.DeviceId, x.Name }).IsUnique();
    }
}

internal sealed class DeviceProtocolConfiguration : IEntityTypeConfiguration<DeviceProtocol>
{
    public void Configure(EntityTypeBuilder<DeviceProtocol> b)
    {
        b.ToTable("device_protocols");
        b.HasKey(x => new { x.DeviceId, x.Protocol });
        b.Property(x => x.Protocol).HasMaxLength(48);
        b.Property(x => x.Source).AsText();
        b.Property(x => x.RecordedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DeviceAdapterConfigurationConfiguration : IEntityTypeConfiguration<DeviceAdapterConfiguration>
{
    public void Configure(EntityTypeBuilder<DeviceAdapterConfiguration> b)
    {
        b.ToTable("device_adapter_configurations", t => t.HasCheckConstraint("ck_device_adapter_configurations_poll", "poll_interval_seconds between 1 and 86400"));
        b.HasUuidKey();
        b.Property(x => x.AdapterKey).HasMaxLength(48).IsRequired();
        b.Property(x => x.Settings).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'{}'::jsonb").IsRequired();
        b.Property(x => x.PollIntervalSeconds).HasDefaultValue(10);
        b.Property(x => x.Enabled).HasDefaultValue(false);
        b.Property(x => x.KeepOriginalPayload).HasDefaultValue(false);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.DeviceId).IsUnique();
    }
}

internal sealed class DeviceConnectionConfiguration : IEntityTypeConfiguration<DeviceConnection>
{
    public void Configure(EntityTypeBuilder<DeviceConnection> b)
    {
        b.ToTable("device_connections");
        b.HasUuidKey();
        b.Property(x => x.AdapterKey).HasMaxLength(48).IsRequired();
        b.Property(x => x.State).HasMaxLength(32).IsRequired();
        b.Property(x => x.LastErrorCode).HasMaxLength(96);
        b.Property(x => x.Diagnostics).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'{}'::jsonb").IsRequired();
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Device>().WithMany().HasForeignKey(x => x.GatewayDeviceId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.DeviceId).IsUnique();
        b.HasIndex(x => x.GatewayDeviceId);
    }
}

internal sealed class GatewayConfiguration : IEntityTypeConfiguration<Gateway>
{
    public void Configure(EntityTypeBuilder<Gateway> b)
    {
        b.ToTable("gateways");
        b.HasKey(x => x.DeviceId);
        b.Property(x => x.MqttStatus).HasMaxLength(32);
        b.Property(x => x.ModelRuntimeStatus).HasMaxLength(64);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithOne().HasForeignKey<Gateway>(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class GatewaySyncRecordConfiguration : IEntityTypeConfiguration<GatewaySyncRecord>
{
    public void Configure(EntityTypeBuilder<GatewaySyncRecord> b)
    {
        b.ToTable("gateway_sync_history");
        b.HasUuidKey();
        b.Property(x => x.Status).HasMaxLength(32).IsRequired();
        b.Property(x => x.Detail).HasMaxLength(512);
        b.HasOne(x => x.Gateway).WithMany().HasForeignKey(x => x.GatewayDeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.GatewayDeviceId, x.StartedAt });
    }
}

internal sealed class DeviceReadingConfiguration : IEntityTypeConfiguration<DeviceReading>
{
    public void Configure(EntityTypeBuilder<DeviceReading> b)
    {
        b.ToTable("device_readings", t =>
        {
            t.HasComment("Canonical telemetry envelope: one row per metric value, whatever the device and protocol.");
            t.HasCheckConstraint("ck_device_readings_gateway_is_not_source", "gateway_id is distinct from source_device_id");
        });
        b.HasKey(x => x.EventId);
        b.Property(x => x.EventId).ValueGeneratedNever();
        b.Property(x => x.DeviceCategory).HasMaxLength(128);
        b.Property(x => x.DeviceType).HasMaxLength(128);
        b.Property(x => x.Protocol).HasMaxLength(48).IsRequired();
        b.Property(x => x.MetricName).HasMaxLength(128).IsRequired();
        b.Property(x => x.TextValue).HasMaxLength(2048);
        b.Property(x => x.Unit).HasMaxLength(32);
        b.Property(x => x.DataType).HasMaxLength(16).IsRequired();
        b.Property(x => x.Quality).HasMaxLength(16).IsRequired();
        b.Property(x => x.QualityDetail).HasMaxLength(512);
        b.Property(x => x.OriginalPayloadReference).HasMaxLength(512);
        b.Property(x => x.SchemaVersion).HasDefaultValue(1);
        b.Property(x => x.ReceivedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.SourceDevice).WithMany().HasForeignKey(x => x.SourceDeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Device>().WithMany().HasForeignKey(x => x.GatewayId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.SourceDeviceId, x.MetricName, x.Timestamp });
        b.HasIndex(x => x.Timestamp);
        b.HasIndex(x => x.ProjectId);
    }
}

internal sealed class DeviceHealthRecordConfiguration : IEntityTypeConfiguration<DeviceHealthRecord>
{
    public void Configure(EntityTypeBuilder<DeviceHealthRecord> b)
    {
        b.ToTable("device_health_history");
        b.HasUuidKey();
        b.Property(x => x.Health).HasMaxLength(32).IsRequired();
        b.Property(x => x.Metrics).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'{}'::jsonb").IsRequired();
        b.Property(x => x.Detail).HasMaxLength(512);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.DeviceId, x.RecordedAt });
    }
}

internal static class PlatformErrorConfiguration
{
    public static void Common<T>(EntityTypeBuilder<T> b, string table) where T : PlatformError
    {
        b.ToTable(table);
        b.HasUuidKey();
        b.Property(x => x.Component).HasMaxLength(96).IsRequired();
        b.Property(x => x.Category).HasMaxLength(32).IsRequired();
        b.Property(x => x.Severity).HasMaxLength(16).IsRequired();
        b.Property(x => x.ErrorCode).HasMaxLength(128).IsRequired();
        b.Property(x => x.OriginalError).HasMaxLength(4000).IsRequired();
        b.Property(x => x.Message).HasMaxLength(512).IsRequired();
        b.Property(x => x.CorrelationId).HasMaxLength(64).IsRequired();
        b.Property(x => x.Resolution).HasMaxLength(16).HasDefaultValue("Open").IsRequired();
        b.Property(x => x.Occurrences).HasDefaultValue(1L);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Device>().WithMany().HasForeignKey(x => x.GatewayId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Model>().WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<DeploymentCampaign>().WithMany().HasForeignKey(x => x.DeploymentId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.DeviceId, x.OccurredAt });
        b.HasIndex(x => new { x.Severity, x.OccurredAt });
        b.HasIndex(x => x.ProjectId);
        b.HasIndex(x => x.Resolution);
    }
}

internal sealed class DeviceErrorConfiguration : IEntityTypeConfiguration<DeviceError>
{
    public void Configure(EntityTypeBuilder<DeviceError> b) => PlatformErrorConfiguration.Common(b, "device_errors");
}

internal sealed class AdapterErrorConfiguration : IEntityTypeConfiguration<AdapterError>
{
    public void Configure(EntityTypeBuilder<AdapterError> b)
    {
        PlatformErrorConfiguration.Common(b, "adapter_errors");
        b.Property(x => x.AdapterKey).HasMaxLength(48).IsRequired();
    }
}

internal sealed class ModelMetadataConfiguration : IEntityTypeConfiguration<ModelMetadata>
{
    public void Configure(EntityTypeBuilder<ModelMetadata> b)
    {
        b.ToTable("model_metadata");
        b.HasKey(x => x.ModelVersionId);
        b.Property(x => x.ProducerName).HasMaxLength(128);
        b.Property(x => x.ProducerVersion).HasMaxLength(64);
        b.Property(x => x.Domain).HasMaxLength(128);
        b.Property(x => x.GraphName).HasMaxLength(256);
        b.Property(x => x.Description).HasMaxLength(2048);
        foreach (var json in new[] { nameof(ModelMetadata.Opsets), nameof(ModelMetadata.Operators), nameof(ModelMetadata.ExternalFiles), nameof(ModelMetadata.Properties) })
        {
            b.Property<string>(json).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        }

        b.Property(x => x.ExtractedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.ModelVersion).WithOne().HasForeignKey<ModelMetadata>(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal static class ModelTensorConfiguration
{
    public static void Common<T>(EntityTypeBuilder<T> b, string table) where T : ModelTensor
    {
        b.ToTable(table);
        b.HasUuidKey();
        b.Property(x => x.Name).HasMaxLength(256).IsRequired();
        b.Property(x => x.ElementType).HasMaxLength(32).IsRequired();
        b.Property(x => x.Shape).HasColumnType(ConfigurationExtensions.Jsonb);
        b.Property(x => x.Kind).HasMaxLength(32).IsRequired();
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.ModelVersionId, x.Ordinal }).IsUnique();
    }
}

internal sealed class ModelInputConfiguration : IEntityTypeConfiguration<ModelInput>
{
    public void Configure(EntityTypeBuilder<ModelInput> b) => ModelTensorConfiguration.Common(b, "model_inputs");
}

internal sealed class ModelOutputConfiguration : IEntityTypeConfiguration<ModelOutput>
{
    public void Configure(EntityTypeBuilder<ModelOutput> b) => ModelTensorConfiguration.Common(b, "model_outputs");
}

internal sealed class ModelValidationResultConfiguration : IEntityTypeConfiguration<ModelValidationResult>
{
    public void Configure(EntityTypeBuilder<ModelValidationResult> b)
    {
        b.ToTable("model_validation_results");
        b.HasUuidKey();
        b.Property(x => x.CheckName).HasMaxLength(64).IsRequired();
        b.Property(x => x.Outcome).HasMaxLength(16).IsRequired();
        b.Property(x => x.Detail).HasMaxLength(1024).IsRequired();
        b.Property(x => x.ValidatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.ModelVersionId);
    }
}

internal sealed class ModelDeviceCompatibilityResultConfiguration : IEntityTypeConfiguration<ModelDeviceCompatibilityResult>
{
    public void Configure(EntityTypeBuilder<ModelDeviceCompatibilityResult> b)
    {
        b.ToTable("model_device_compatibility");
        b.HasUuidKey();
        b.Property(x => x.Result).HasMaxLength(32).IsRequired();
        b.Property(x => x.ExecutionPath).HasMaxLength(16).IsRequired();
        b.Property(x => x.Checks).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.EvaluatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Device>().WithMany().HasForeignKey(x => x.ExecutionDeviceId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.ModelVersionId, x.DeviceId }).IsUnique();
    }
}

internal sealed class DeviceInputMappingConfiguration : IEntityTypeConfiguration<DeviceInputMapping>
{
    public void Configure(EntityTypeBuilder<DeviceInputMapping> b)
    {
        b.ToTable("device_input_mappings", t => t.HasCheckConstraint("ck_device_input_mappings_max_age", "max_age_seconds between 1 and 86400"));
        b.HasUuidKey();
        b.Property(x => x.ModelInput).HasMaxLength(128).IsRequired();
        b.Property(x => x.Fields).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'[]'::jsonb").IsRequired();
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Model).WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.DeviceId, x.ModelId, x.ModelInput }).IsUnique();
        b.HasIndex(x => x.ModelId);
    }
}
