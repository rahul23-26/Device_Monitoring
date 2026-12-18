using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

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
                // A short interruption is retried; a real outage must be reported to the caller within seconds, not after half a minute.
                npgsql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(2), errorCodesToAdd: null);
                npgsql.MigrationsAssembly(typeof(EdgeAiDbContext).Assembly.FullName);
            })
            // Child rows without a filter of their own are only read through their filtered parent.
            .ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning))
            .UseSnakeCaseNamingConvention();
    }
}
