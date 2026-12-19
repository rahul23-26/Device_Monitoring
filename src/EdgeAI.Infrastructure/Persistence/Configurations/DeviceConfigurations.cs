using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class DeviceClassConfiguration : IEntityTypeConfiguration<DeviceClass>
{
    public void Configure(EntityTypeBuilder<DeviceClass> b)
    {
        b.ToTable("device_classes");
        b.HasUuidKey();
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Architecture).HasMaxLength(16).IsRequired();
        b.Property(x => x.Description).HasMaxLength(512);
        b.Property(x => x.SupportedFormats)
            .HasConversion(
                v => v.Select(f => f.ToString()).ToArray(),
                v => v.Select(s => Enum.Parse<ModelFormat>(s, true)).ToList(),
                new ValueComparer<IList<ModelFormat>>(
                    (a, c) => a != null && c != null && a.SequenceEqual(c),
                    v => v.Aggregate(0, (h, f) => HashCode.Combine(h, f)),
                    v => v.ToList()))
            .HasColumnType("text[]")
            .IsRequired();
        b.Property(x => x.SupportsLocalPythonRuntime).HasDefaultValue(false);
        b.HasIndex(x => x.Code).IsUnique();
    }
}

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> b)
    {
        b.ToTable("devices", t => t.HasComment("Spec: DeviceRegistry"));
        b.HasUuidKey();
        b.Property(x => x.DeviceCode).HasMaxLength(64).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Location).HasMaxLength(256);
        b.Property(x => x.Status).AsText().HasDefaultValue(DeviceStatus.Offline);
        b.Property(x => x.Health).AsText().HasDefaultValue(DeviceHealth.Unknown);
        b.Property(x => x.DataSource).AsText().HasDefaultValue(DeviceDataSource.Unknown);
        b.Property(x => x.TestFaults).HasDefaultValue(false);
        b.Property(x => x.AgentVersion).HasMaxLength(32);
        b.Property(x => x.OsVersion).HasMaxLength(128);
        b.Property(x => x.IpAddress).HasMaxLength(64);
        b.Property(x => x.Hostname).HasMaxLength(253);
        b.Property(x => x.Project).HasMaxLength(128);
        b.Property(x => x.Configuration).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'{}'::jsonb").IsRequired();
        b.Property(x => x.HardwareInfo).HasColumnType(ConfigurationExtensions.Jsonb).HasDefaultValueSql("'{}'::jsonb").IsRequired();
        b.Property(x => x.RegisteredAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.DeviceClass).WithMany(c => c.Devices).HasForeignKey(x => x.DeviceClassId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.CurrentModelVersion).WithMany().HasForeignKey(x => x.CurrentModelVersionId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.DeviceCode).IsUnique();
        b.HasIndex(x => x.Status);
        b.HasIndex(x => x.DeviceClassId);
        b.HasIndex(x => x.LastSeenAt);
        b.HasIndex(x => x.Location);
        b.HasIndex(x => x.Project);
        b.HasIndex(x => x.CurrentModelVersionId);
    }
}

internal sealed class DeviceGroupConfiguration : IEntityTypeConfiguration<DeviceGroup>
{
    public void Configure(EntityTypeBuilder<DeviceGroup> b)
    {
        b.ToTable("device_groups");
        b.HasUuidKey();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(512);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasIndex(x => x.Name).IsUnique();
    }
}

internal sealed class DeviceGroupMappingConfiguration : IEntityTypeConfiguration<DeviceGroupMapping>
{
    public void Configure(EntityTypeBuilder<DeviceGroupMapping> b)
    {
        b.ToTable("device_group_mapping");
        b.HasKey(x => new { x.DeviceId, x.GroupId });
        b.Property(x => x.AddedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany(d => d.GroupMappings).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Group).WithMany(g => g.DeviceMappings).HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.GroupId);
    }
}

internal sealed class DeviceCertificateConfiguration : IEntityTypeConfiguration<DeviceCertificate>
{
    public void Configure(EntityTypeBuilder<DeviceCertificate> b)
    {
        b.ToTable("device_certificates");
        b.HasUuidKey();
        b.Property(x => x.SerialNumber).HasMaxLength(64).IsRequired();
        b.Property(x => x.ThumbprintSha256).Sha256Hex();
        b.Property(x => x.Subject).HasMaxLength(256).IsRequired();
        b.Property(x => x.Status).AsText().HasDefaultValue(CertificateStatus.Active);
        b.Property(x => x.RevocationReason).HasMaxLength(256);
        b.Property(x => x.IssuedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Device).WithMany(d => d.Certificates).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.SerialNumber).IsUnique();
        b.HasIndex(x => x.ThumbprintSha256).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.Status });
    }
}

internal sealed class DeviceEnrollmentTokenConfiguration : IEntityTypeConfiguration<DeviceEnrollmentToken>
{
    public void Configure(EntityTypeBuilder<DeviceEnrollmentToken> b)
    {
        b.ToTable("device_enrollment_tokens");
        b.HasUuidKey();
        b.Property(x => x.TokenHash).Sha256Hex();
        b.Property(x => x.Description).HasMaxLength(256);
        b.Property(x => x.DeviceCode).HasMaxLength(64);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.DeviceClass).WithMany().HasForeignKey(x => x.DeviceClassId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(x => x.DeviceGroup).WithMany().HasForeignKey(x => x.DeviceGroupId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<Device>().WithMany().HasForeignKey(x => x.UsedByDeviceId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.HasIndex(x => x.ExpiresAt);
    }
}
