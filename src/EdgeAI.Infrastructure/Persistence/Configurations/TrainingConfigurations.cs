using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class TrainingDatasetConfiguration : IEntityTypeConfiguration<TrainingDataset>
{
    public void Configure(EntityTypeBuilder<TrainingDataset> b)
    {
        b.ToTable("training_datasets");
        b.HasUuidKey();
        b.Property(x => x.SchemaKey).HasMaxLength(32).IsRequired();
        b.Property(x => x.Features).HasColumnType("text[]").IsRequired();
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.DeviceId, x.SchemaKey }).IsUnique();
        b.HasIndex(x => x.SchemaKey);
    }
}

internal sealed class TrainingReadingConfiguration : IEntityTypeConfiguration<TrainingReading>
{
    public void Configure(EntityTypeBuilder<TrainingReading> b)
    {
        b.ToTable("training_readings");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.Values).HasColumnType("double precision[]").IsRequired();
        b.HasOne(x => x.Dataset).WithMany().HasForeignKey(x => x.DatasetId).OnDelete(DeleteBehavior.Cascade);
        // Idempotent: an agent that re-sends a batch after a lost answer does not add the readings twice.
        b.HasIndex(x => new { x.DatasetId, x.Ts }).IsUnique();
        b.HasIndex(x => x.Ts).HasMethod("brin").HasDatabaseName("brin_training_readings_ts");
    }
}

internal sealed class TrainingRunConfiguration : IEntityTypeConfiguration<TrainingRun>
{
    public void Configure(EntityTypeBuilder<TrainingRun> b)
    {
        b.ToTable("training_runs");
        b.HasUuidKey();
        b.Property(x => x.Scope).AsText();
        b.Property(x => x.TrainedOn).AsText();
        b.Property(x => x.Status).AsText();
        b.Property(x => x.DeviceCodes).HasColumnType("text[]").IsRequired();
        b.Property(x => x.SchemaKey).HasMaxLength(32).IsRequired();
        b.Property(x => x.Features).HasColumnType("text[]").IsRequired();
        b.Property(x => x.LeftOut).HasColumnType("text[]").IsRequired();
        b.Property(x => x.CurrentModelVersion).HasMaxLength(64);
        b.Property(x => x.Reason).HasMaxLength(1024).IsRequired();
        b.Property(x => x.Metrics).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.ModelObjectKey).HasMaxLength(512);
        b.Property(x => x.BaselineStats).HasColumnType(ConfigurationExtensions.Jsonb);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<DeviceClass>().WithMany().HasForeignKey(x => x.DeviceClassId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<DeviceCategory>().WithMany().HasForeignKey(x => x.DeviceCategoryId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Model>().WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<ModelVersion>().WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<DeploymentCampaign>().WithMany().HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.DeviceId, x.AgentRunId }).IsUnique().HasFilter("agent_run_id IS NOT NULL");
        b.HasIndex(x => new { x.DeviceId, x.CreatedAt }).IsDescending(false, true);
        b.HasIndex(x => new { x.Scope, x.SchemaKey, x.CreatedAt }).IsDescending(false, false, true);
        b.HasIndex(x => x.Status);
    }
}
