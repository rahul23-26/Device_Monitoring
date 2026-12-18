using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class InferenceTelemetryConfiguration : IEntityTypeConfiguration<InferenceTelemetry>
{
    public void Configure(EntityTypeBuilder<InferenceTelemetry> b)
    {
        b.ToTable("inference_telemetry");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.LatencyP50Ms).HasColumnName("latency_p50_ms");
        b.Property(x => x.LatencyP95Ms).HasColumnName("latency_p95_ms");
        b.Property(x => x.InputStats).HasColumnType(ConfigurationExtensions.Jsonb);
        b.Property(x => x.ErrorSamples).HasColumnType(ConfigurationExtensions.Jsonb);
        b.Property(x => x.AnomalySamples).HasColumnType(ConfigurationExtensions.Jsonb);
        b.Property(x => x.DataSource).AsText().HasDefaultValue(DeviceDataSource.Unknown);
        b.Property(x => x.ReceivedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        // Idempotent ingestion: a device may re-send a batch after a lost ACK.
        b.HasIndex(x => new { x.DeviceId, x.BatchId }).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.WindowStart }).IsDescending(false, true);
        b.HasIndex(x => new { x.ModelVersionId, x.WindowStart }).IsDescending(false, true);
        b.HasIndex(x => x.WindowStart).HasMethod("brin").HasDatabaseName("brin_inference_telemetry_window_start");
        b.HasIndex(x => x.ReceivedAt).HasMethod("brin").HasDatabaseName("brin_inference_telemetry_received_at");
    }
}

internal sealed class DeviceLatestTelemetryConfiguration : IEntityTypeConfiguration<DeviceLatestTelemetry>
{
    public void Configure(EntityTypeBuilder<DeviceLatestTelemetry> b) => b.HasNoKey().ToView("device_latest_telemetry");
}

internal sealed class DeviceTelemetryConfiguration : IEntityTypeConfiguration<DeviceTelemetry>
{
    public void Configure(EntityTypeBuilder<DeviceTelemetry> b)
    {
        b.ToTable("device_telemetry");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.AgentVersion).HasMaxLength(32);
        b.Property(x => x.ReceivedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.SetNull);
        // Idempotent ingestion: a device never takes two samples at the same instant.
        b.HasIndex(x => new { x.DeviceId, x.CollectedAt }).IsDescending(false, true).IsUnique();
        b.HasIndex(x => x.ReceivedAt).HasMethod("brin").HasDatabaseName("brin_device_telemetry_received_at");
        b.HasIndex(x => x.CollectedAt).HasMethod("brin").HasDatabaseName("brin_device_telemetry_collected_at");
    }
}

internal sealed class ModelDriftMetricConfiguration : IEntityTypeConfiguration<ModelDriftMetric>
{
    public void Configure(EntityTypeBuilder<ModelDriftMetric> b)
    {
        b.ToTable("model_drift_metrics");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.FeatureName).HasMaxLength(64).IsRequired();
        b.Property(x => x.DriftLevel).AsText();
        b.Property(x => x.ComputedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.ModelVersionId, x.FeatureName, x.WindowStart }).IsDescending(false, false, true);
        b.HasIndex(x => x.DriftLevel).HasFilter("drift_level <> 'None'").HasDatabaseName("ix_model_drift_metrics_active_drift");
        b.HasIndex(x => x.WindowStart).HasMethod("brin").HasDatabaseName("brin_model_drift_metrics_window_start");
    }
}
