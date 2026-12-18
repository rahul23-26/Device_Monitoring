using System.Reflection;
using EdgeAI.Application.Abstractions;
using EdgeAI.Domain.Entities;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EdgeAI.Infrastructure.Bootstrap;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Apply pending EF migrations at start-up (dev/demo profiles; production uses the SQL scripts).</summary>
    public bool MigrateOnStartup { get; set; }
    /// <summary>Run the embedded seed scripts (idempotent) at start-up.</summary>
    public bool SeedOnStartup { get; set; }
}

public sealed class BootstrapOptions
{
    public const string SectionName = "Bootstrap";

    public string AdminUsername { get; set; } = "admin";
    public string AdminEmail { get; set; } = "admin@edgeai.local";
    /// <summary>Initial administrator password. Read from Vault/environment; the admin is created only when no user exists.</summary>
    public string? AdminPassword { get; set; }
}

/// <summary>Start-up steps: migrate, seed, create the first administrator. Safe to run on every start.</summary>
public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration configuration, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var dbOptions = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        var bootstrap = configuration.GetSection(BootstrapOptions.SectionName).Get<BootstrapOptions>() ?? new BootstrapOptions();

        using var scope = services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");
        var db = scope.ServiceProvider.GetRequiredService<EdgeAiDbContext>();

        if (dbOptions.MigrateOnStartup)
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
            if (pending.Count > 0)
            {
                logger.LogInformation("Applying {Count} pending migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
                await db.Database.MigrateAsync(ct);
            }
        }

        if (dbOptions.SeedOnStartup)
        {
            await RunEmbeddedSeedsAsync(db, logger, ct);
        }

        await EnsureAdminAsync(scope.ServiceProvider, db, bootstrap, logger, ct);
    }

    private static async Task RunEmbeddedSeedsAsync(EdgeAiDbContext db, ILogger logger, CancellationToken ct)
    {
        var assembly = typeof(DatabaseInitializer).Assembly;
        var names = assembly.GetManifestResourceNames().Where(n => n.StartsWith("SeedData.", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal);
        foreach (var name in names)
        {
            await using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync(ct);
            await db.Database.ExecuteSqlRawAsync(sql, ct);
            logger.LogInformation("Seed applied: {Seed}", name);
        }
    }

    private static async Task EnsureAdminAsync(IServiceProvider sp, EdgeAiDbContext db, BootstrapOptions bootstrap, ILogger logger, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(ct))
        {
            await SetBlankAdminPasswordAsync(sp, db, bootstrap, logger, ct);
            return;
        }

        if (string.IsNullOrWhiteSpace(bootstrap.AdminPassword))
        {
            logger.LogWarning("No users exist and Bootstrap:AdminPassword is not set; no administrator was created. Set it via Vault or environment (Bootstrap__AdminPassword).");
            return;
        }

        var adminRole = await db.Roles.SingleOrDefaultAsync(r => r.Name == RoleNames.Administrator, ct);
        if (adminRole is null)
        {
            logger.LogError("Administrator role is missing; run the seed scripts before bootstrapping the admin user.");
            return;
        }

        var hasher = sp.GetRequiredService<IPasswordHasher>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var admin = new User
        {
            Username = bootstrap.AdminUsername,
            Email = bootstrap.AdminEmail,
            FullName = "Platform Administrator",
            PasswordHash = hasher.Hash(bootstrap.AdminPassword),
            CreatedAt = now,
            UpdatedAt = now,
        };
        admin.UserRoles.Add(new UserRole { RoleId = adminRole.Id, AssignedAt = now });
        db.Users.Add(admin);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Bootstrap administrator '{Username}' created.", admin.Username);
    }

    /// <summary>
    /// A database copied from another installation (the demo snapshot in infrastructure/docker/demo-data) carries that
    /// installation's administrator. Its loader empties the administrator's password hash, and this sets it from
    /// Bootstrap:AdminPassword, so every installation signs in with its own secret. A password that is set is never changed.
    /// </summary>
    private static async Task SetBlankAdminPasswordAsync(IServiceProvider sp, EdgeAiDbContext db, BootstrapOptions bootstrap, ILogger logger, CancellationToken ct)
    {
        var admin = await db.Users.SingleOrDefaultAsync(u => u.Username == bootstrap.AdminUsername && u.PasswordHash == string.Empty, ct);
        if (admin is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(bootstrap.AdminPassword))
        {
            logger.LogWarning("Administrator '{Username}' has no password and Bootstrap:AdminPassword is not set; nobody can sign in as this user.", admin.Username);
            return;
        }

        admin.PasswordHash = sp.GetRequiredService<IPasswordHasher>().Hash(bootstrap.AdminPassword);
        admin.FailedLoginCount = 0;
        admin.LockedUntil = null;
        admin.UpdatedAt = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        await db.SaveChangesAsync(ct);
        logger.LogWarning("Administrator '{Username}' had no password (copied database); it was set from Bootstrap:AdminPassword.", admin.Username);
    }
}
