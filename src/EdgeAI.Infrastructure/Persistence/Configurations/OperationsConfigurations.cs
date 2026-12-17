using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("notifications");
        b.HasUuidKey();
        b.Property(x => x.Type).HasMaxLength(64).IsRequired();
        b.Property(x => x.Severity).AsText();
        b.Property(x => x.Title).HasMaxLength(256).IsRequired();
        b.Property(x => x.Message).HasMaxLength(2048).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(64);
        b.Property(x => x.IsRead).HasDefaultValue(false);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAt }).IsDescending(false, false, true);
        b.HasIndex(x => new { x.EntityType, x.EntityId });
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("audit_logs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.OccurredAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.ActorType).AsText();
        b.Property(x => x.Action).HasMaxLength(64).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(64);
        b.Property(x => x.Outcome).AsText();
        b.Property(x => x.IpAddress).HasMaxLength(64);
        b.Property(x => x.UserAgent).HasMaxLength(512);
        b.Property(x => x.RequestId).HasMaxLength(64);
        b.Property(x => x.Details).HasColumnType(ConfigurationExtensions.Jsonb);
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.OccurredAt).HasMethod("brin").HasDatabaseName("brin_audit_logs_occurred_at");
        b.HasIndex(x => new { x.EntityType, x.EntityId });
        b.HasIndex(x => new { x.UserId, x.OccurredAt }).IsDescending(false, true);
        b.HasIndex(x => x.Action);
    }
}

internal sealed class SystemConfigurationConfiguration : IEntityTypeConfiguration<SystemConfiguration>
{
    public void Configure(EntityTypeBuilder<SystemConfiguration> b)
    {
        b.ToTable("system_configurations");
        b.HasKey(x => x.Key);
        b.Property(x => x.Key).HasMaxLength(128);
        b.Property(x => x.Value).HasMaxLength(4096).IsRequired();
        b.Property(x => x.ValueType).AsText();
        b.Property(x => x.Description).HasMaxLength(512);
        b.Property(x => x.IsSecretReference).HasDefaultValue(false);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
