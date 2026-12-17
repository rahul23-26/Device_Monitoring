using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Infrastructure.Persistence;

/// <summary>Single place that defines how the context talks to PostgreSQL (runtime and design time).</summary>
public static class EdgeAiDbContextOptions
{
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsHistoryTable(MigrationsHistoryTable);
                npgsql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null);
                npgsql.MigrationsAssembly(typeof(EdgeAiDbContext).Assembly.FullName);
            })
            .UseSnakeCaseNamingConvention();
    }
}
