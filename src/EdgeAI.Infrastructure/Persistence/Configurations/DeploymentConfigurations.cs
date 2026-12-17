using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class DeploymentCampaignConfiguration : IEntityTypeConfiguration<DeploymentCampaign>
{
    public void Configure(EntityTypeBuilder<DeploymentCampaign> b)
    {
        b.ToTable("deployment_campaigns", t =>
        {
            t.HasCheckConstraint("ck_deployment_campaigns_canary_percent", "canary_percent BETWEEN 1 AND 100");
            t.HasCheckConstraint("ck_deployment_campaigns_max_error_rate", "max_error_rate >= 0 AND max_error_rate <= 1");
        });
        b.HasUuidKey();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1024);
        b.Property(x => x.Status).AsText().HasDefaultValue(CampaignStatus.Draft);
        b.Property(x => x.CanaryPercent).HasDefaultValue(10);
        b.Property(x => x.HealthWindowSeconds).HasDefaultValue(60);
        b.Property(x => x.MaxErrorRate).HasPrecision(5, 4).HasDefaultValue(0.05m);
        b.Property(x => x.MaxP95LatencyMs).HasColumnName("max_p95_latency_ms").HasDefaultValue(500);
        b.Property(x => x.MinInferenceSamples).HasDefaultValue(20);
        b.Property(x => x.AutoRollback).HasDefaultValue(true);
        b.Property(x => x.OfflineGraceMinutes).HasDefaultValue(30);
        b.Property(x => x.FailureReason).HasMaxLength(1024);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.Status);
        b.HasIndex(x => x.ModelVersionId);
        b.HasIndex(x => x.CreatedAt).IsDescending();
        b.HasIndex(x => x.ScheduledAt).HasFilter("status = 'Scheduled'");
    }
}

internal sealed class DeploymentCampaignGroupConfiguration : IEntityTypeConfiguration<DeploymentCampaignGroup>
{
    public void Configure(EntityTypeBuilder<DeploymentCampaignGroup> b)
    {
        b.ToTable("deployment_campaign_groups");
        b.HasKey(x => new { x.CampaignId, x.DeviceGroupId });
        b.HasOne(x => x.Campaign).WithMany(c => c.Groups).HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.DeviceGroup).WithMany().HasForeignKey(x => x.DeviceGroupId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.DeviceGroupId);
    }
}

internal sealed class DeploymentTargetConfiguration : IEntityTypeConfiguration<DeploymentTarget>
{
    public void Configure(EntityTypeBuilder<DeploymentTarget> b)
    {
        b.ToTable("deployment_targets");
        b.HasUuidKey();
        b.Property(x => x.Wave).AsText();
        b.Property(x => x.Status).AsText().HasDefaultValue(TargetStatus.Pending);
        b.Property(x => x.LastError).HasMaxLength(1024);
        b.Property(x => x.AttemptCount).HasDefaultValue(0);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Campaign).WithMany(c => c.Targets).HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.PreviousVersion).WithMany().HasForeignKey(x => x.PreviousVersionId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.CampaignId, x.DeviceId }).IsUnique();
        b.HasIndex(x => new { x.CampaignId, x.Status });
        b.HasIndex(x => new { x.CampaignId, x.Wave });
        b.HasIndex(x => x.DeviceId);
    }
}

internal sealed class DeploymentHistoryEntryConfiguration : IEntityTypeConfiguration<DeploymentHistoryEntry>
{
    public void Configure(EntityTypeBuilder<DeploymentHistoryEntry> b)
    {
        b.ToTable("deployment_history");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.EventType).HasMaxLength(64).IsRequired();
        b.Property(x => x.FromStatus).HasMaxLength(32);
        b.Property(x => x.ToStatus).HasMaxLength(32);
        b.Property(x => x.ActorType).AsText();
        b.Property(x => x.Details).HasColumnType(ConfigurationExtensions.Jsonb);
        b.Property(x => x.OccurredAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Campaign).WithMany(c => c.History).HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Target).WithMany().HasForeignKey(x => x.TargetId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.CampaignId, x.OccurredAt });
        b.HasIndex(x => x.TargetId);
    }
}

internal sealed class RollbackRecordConfiguration : IEntityTypeConfiguration<RollbackRecord>
{
    public void Configure(EntityTypeBuilder<RollbackRecord> b)
    {
        b.ToTable("rollback_history");
        b.HasUuidKey();
        b.Property(x => x.TriggerType).AsText();
        b.Property(x => x.TriggerReason).HasMaxLength(1024).IsRequired();
        b.Property(x => x.Status).AsText().HasDefaultValue(RollbackStatus.InProgress);
        b.Property(x => x.DevicesTotal).HasDefaultValue(0);
        b.Property(x => x.DevicesRolledBack).HasDefaultValue(0);
        b.Property(x => x.DevicesFailed).HasDefaultValue(0);
        b.HasOne(x => x.Campaign).WithMany(c => c.Rollbacks).HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.FromVersion).WithMany().HasForeignKey(x => x.FromVersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.ToVersion).WithMany().HasForeignKey(x => x.ToVersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.InitiatedBy).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.CampaignId);
        b.HasIndex(x => x.DetectedAt).IsDescending();
    }
}
