using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal sealed class ModelConfiguration : IEntityTypeConfiguration<Model>
{
    public void Configure(EntityTypeBuilder<Model> b)
    {
        b.ToTable("models", t => t.HasComment("Spec: ModelRegistry"));
        b.HasUuidKey();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1024);
        b.Property(x => x.TaskType).HasMaxLength(64).IsRequired();
        b.Property(x => x.Status).AsText().HasDefaultValue(Domain.Enums.ModelStatus.Active);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasIndex(x => x.Name).IsUnique();
        b.HasIndex(x => x.Status);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ModelVersionConfiguration : IEntityTypeConfiguration<ModelVersion>
{
    public void Configure(EntityTypeBuilder<ModelVersion> b)
    {
        b.ToTable("model_versions");
        b.HasUuidKey();
        b.Property(x => x.Version).HasMaxLength(32).IsRequired();
        b.Property(x => x.Format).AsText();
        b.Property(x => x.InputSpec).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.OutputSpec).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.BaselineStats).HasColumnType(ConfigurationExtensions.Jsonb);
        b.Property(x => x.FileObjectKey).HasMaxLength(512).IsRequired();
        b.Property(x => x.OriginalFileName).HasMaxLength(256).IsRequired();
        b.Property(x => x.ChecksumSha256).Sha256Hex();
        b.Property(x => x.Status).AsText().HasDefaultValue(Domain.Enums.ModelVersionStatus.Uploaded);
        b.Property(x => x.ReleaseNotes).HasMaxLength(2048);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.Property(x => x.UpdatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Model).WithMany(m => m.Versions).HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ModelId, x.Version }).IsUnique();
        b.HasIndex(x => x.Status);
        b.HasIndex(x => x.ChecksumSha256);
    }
}

internal sealed class ModelPackageConfiguration : IEntityTypeConfiguration<ModelPackage>
{
    public void Configure(EntityTypeBuilder<ModelPackage> b)
    {
        b.ToTable("model_packages");
        b.HasUuidKey();
        b.Property(x => x.PackageObjectKey).HasMaxLength(512).IsRequired();
        b.Property(x => x.Manifest).HasColumnType(ConfigurationExtensions.Jsonb).IsRequired();
        b.Property(x => x.ManifestSha256).Sha256Hex();
        b.Property(x => x.PackageSha256).Sha256Hex();
        b.Property(x => x.IsCurrent).HasDefaultValue(true);
        b.Property(x => x.CreatedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.ModelVersion).WithMany(v => v.Packages).HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        // Exactly one current package per version.
        b.HasIndex(x => x.ModelVersionId).IsUnique().HasFilter("is_current").HasDatabaseName("ux_model_packages_current_per_version");
    }
}

internal sealed class ModelSignatureConfiguration : IEntityTypeConfiguration<ModelSignature>
{
    public void Configure(EntityTypeBuilder<ModelSignature> b)
    {
        b.ToTable("model_signatures");
        b.HasUuidKey();
        b.Property(x => x.Algorithm).HasMaxLength(32).IsRequired();
        b.Property(x => x.KeyId).HasMaxLength(128).IsRequired();
        b.Property(x => x.SignatureBase64).HasMaxLength(1024).IsRequired();
        b.Property(x => x.VerificationStatus).AsText().HasDefaultValue(Domain.Enums.SignatureVerificationStatus.Pending);
        b.Property(x => x.VerificationDetail).HasMaxLength(1024);
        b.Property(x => x.SignedAt).HasDefaultValueSql(ConfigurationExtensions.Now);
        b.HasOne(x => x.Package).WithMany(p => p.Signatures).HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.SignedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.VerifiedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.PackageId, x.SignedAt });
    }
}

internal sealed class DeviceModelCompatibilityConfiguration : IEntityTypeConfiguration<DeviceModelCompatibility>
{
    public void Configure(EntityTypeBuilder<DeviceModelCompatibility> b)
    {
        b.ToTable("device_model_compatibility");
        b.HasKey(x => new { x.ModelVersionId, x.DeviceClassId });
        b.HasOne(x => x.ModelVersion).WithMany(v => v.CompatibleClasses).HasForeignKey(x => x.ModelVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.DeviceClass).WithMany().HasForeignKey(x => x.DeviceClassId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.DeviceClassId);
    }
}
