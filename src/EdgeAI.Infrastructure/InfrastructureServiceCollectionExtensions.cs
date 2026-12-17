using System.Security.Cryptography;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Auth;
using EdgeAI.Infrastructure.Audit;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EdgeAI.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public const string ConnectionStringName = "EdgeAi";

    /// <summary>
    /// Registers persistence and security services. Configuration values are resolved lazily (at first use) so
    /// sources added after registration, such as Vault or a test host's in-memory settings, are honoured.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddPooledDbContextFactory<EdgeAiDbContext>((sp, o) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} is not configured (expected from Vault or the EDGEAI_ConnectionStrings__{ConnectionStringName} environment variable).");
            }

            EdgeAiDbContextOptions.Configure(o, connectionString);
        });
        // One context per scope, rented from the pool and returned when the scope ends.
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<EdgeAiDbContext>>().CreateDbContext());
        services.AddScoped<IEdgeAiDbContext>(sp => sp.GetRequiredService<EdgeAiDbContext>());

        services.AddSingleton(TimeProvider.System);
        services.AddOptions<AuthOptions>()
            .BindConfiguration(AuthOptions.SectionName)
            .PostConfigure<IHostEnvironment>((o, env) =>
            {
                if (string.IsNullOrWhiteSpace(o.SigningKey) && env.IsDevelopment() && o.DevelopmentEphemeralKey)
                {
                    // Development convenience only: tokens become invalid on restart, nothing is persisted.
                    o.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
                }
            })
            .Validate(o => !string.IsNullOrWhiteSpace(o.SigningKey), "Jwt:SigningKey is not configured. Provide it through Vault or the EDGEAI_Jwt__SigningKey environment variable.")
            .Validate(o => System.Text.Encoding.UTF8.GetByteCount(o.SigningKey ?? string.Empty) >= 32, "Jwt:SigningKey must be at least 32 bytes.")
            .ValidateOnStart();
        services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddScoped<IAuditWriter, EfAuditWriter>();
        return services;
    }
}
