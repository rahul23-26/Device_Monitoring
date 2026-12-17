using EdgeAI.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EdgeAI.Infrastructure.Persistence.Configurations;

internal static class ConfigurationExtensions
{
    public const string Jsonb = "jsonb";
    public const string Now = "now()";

    /// <summary>Enums are stored as readable text (max 32) so SQL consumers and DBeaver users can filter without a lookup.</summary>
    public static PropertyBuilder<TEnum> AsText<TEnum>(this PropertyBuilder<TEnum> builder) where TEnum : struct, Enum =>
        builder.HasConversion<string>().HasMaxLength(32);

    public static PropertyBuilder<TEnum?> AsText<TEnum>(this PropertyBuilder<TEnum?> builder) where TEnum : struct, Enum =>
        builder.HasConversion<string>().HasMaxLength(32);

    public static EntityTypeBuilder<T> HasUuidKey<T>(this EntityTypeBuilder<T> builder) where T : Entity
    {
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        return builder;
    }

    public static PropertyBuilder<string> Sha256Hex(this PropertyBuilder<string> builder) => builder.HasMaxLength(64).IsRequired();
}
