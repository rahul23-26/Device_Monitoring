using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class OrganisationConfiguration : IEntityTypeConfiguration<Organisation>
{
    public void Configure(EntityTypeBuilder<Organisation> b)
    {
        b.ToTable("organisations");
        b.HasUuidKey();
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasIndex(x => x.Code).IsUnique();
    }
}

internal sealed class ApprovalRequestConfiguration : IEntityTypeConfiguration<ApprovalRequest>
{
    public void Configure(EntityTypeBuilder<ApprovalRequest> b)
    {
        b.ToTable("approval_requests", t => t.HasCheckConstraint("ck_approval_requests_two_people", "decided_by IS NULL OR status = 'Withdrawn' OR decided_by <> requested_by"));
        b.HasUuidKey();
        b.Property(x => x.Action).HasMaxLength(64).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(64).IsRequired();
        b.Property(x => x.Summary).HasMaxLength(2048).IsRequired();
        b.Property(x => x.Status).AsText();
        b.Property(x => x.RequestComment).HasMaxLength(1024);
        b.Property(x => x.DecisionComment).HasMaxLength(1024);
        b.Property(x => x.RequestedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasOne(x => x.RequestedByUser).WithMany().HasForeignKey(x => x.RequestedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.DecidedByUser).WithMany().HasForeignKey(x => x.DecidedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.EntityType, x.EntityId }).IsUnique().HasFilter("status IN ('Pending', 'Approved')").HasDatabaseName("ux_approval_requests_open");
        b.HasIndex(x => new { x.Status, x.RequestedAt }).IsDescending(false, true);
    }
}

internal sealed class AnomalyReviewConfiguration : IEntityTypeConfiguration<AnomalyReview>
{
    public void Configure(EntityTypeBuilder<AnomalyReview> b)
    {
        b.ToTable("anomaly_reviews");
        b.HasUuidKey();
        b.Property(x => x.Status).AsText();
        b.Property(x => x.Note).HasMaxLength(1024);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.ReviewedByUser).WithMany().HasForeignKey(x => x.ReviewedBy).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.DeviceId, x.WindowStart }).IsUnique();
        b.HasIndex(x => new { x.Status, x.WindowStart }).IsDescending(false, true);
    }
}

internal sealed class ModelEvaluationConfiguration : IEntityTypeConfiguration<ModelEvaluation>
{
    public void Configure(EntityTypeBuilder<ModelEvaluation> b)
    {
        b.ToTable("model_evaluations");
        b.HasUuidKey();
        b.Property(x => x.Dataset).HasMaxLength(128).IsRequired();
        b.Property(x => x.Metrics).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.Checks).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.ModelVersion).WithMany().HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.ModelVersionId, x.CreatedAt }).IsDescending(false, true);
    }
}

internal sealed class WebhookConnectorConfiguration : IEntityTypeConfiguration<WebhookConnector>
{
    public void Configure(EntityTypeBuilder<WebhookConnector> b)
    {
        b.ToTable("webhook_connectors");
        b.HasUuidKey();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Url).HasMaxLength(1024).IsRequired();
        b.Property(x => x.Events).HasColumnType("text[]").IsRequired();
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.Name).IsUnique();
    }
}

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> b)
    {
        b.ToTable("webhook_deliveries");
        b.HasUuidKey();
        b.Property(x => x.EventType).HasMaxLength(64).IsRequired();
        b.Property(x => x.Payload).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.Status).AsText();
        b.Property(x => x.LastError).HasMaxLength(512);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Connector).WithMany().HasForeignKey(x => x.ConnectorId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.NextAttemptAt).HasFilter("status = 'Pending'").HasDatabaseName("ix_webhook_deliveries_due");
        b.HasIndex(x => new { x.ConnectorId, x.CreatedAt }).IsDescending(false, true);
    }
}

internal sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> b)
    {
        b.ToTable("documents");
        b.HasUuidKey();
        b.Property(x => x.EntityType).HasMaxLength(64).IsRequired();
        b.Property(x => x.FileName).HasMaxLength(255).IsRequired();
        b.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
        b.Property(x => x.ChecksumSha256).Sha256Hex();
        b.Property(x => x.ObjectKey).HasMaxLength(512).IsRequired();
        b.Property(x => x.Description).HasMaxLength(512);
        b.Property(x => x.UploadedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.UploadedByUser).WithMany().HasForeignKey(x => x.UploadedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.EntityType, x.EntityId });
    }
}

internal sealed class AssistantRequestConfiguration : IEntityTypeConfiguration<AssistantRequest>
{
    public void Configure(EntityTypeBuilder<AssistantRequest> b)
    {
        b.ToTable("assistant_requests");
        b.HasUuidKey();
        b.Property(x => x.Kind).HasMaxLength(64).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(64);
        b.Property(x => x.Language).HasMaxLength(8).IsRequired();
        b.Property(x => x.Model).HasMaxLength(64).IsRequired();
        b.Property(x => x.Answer).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.CostUsd).HasPrecision(12, 6);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.CreatedAt);
        b.HasIndex(x => new { x.EntityType, x.EntityId });
    }
}
