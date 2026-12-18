using System.Security.Cryptography;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Assistant;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Auth;
using EdgeAI.Application.Telemetry;
using EdgeAI.Infrastructure.Assistant;
using EdgeAI.Infrastructure.Audit;
using EdgeAI.Infrastructure.Messaging;
using EdgeAI.Infrastructure.Persistence;
using EdgeAI.Infrastructure.Security;
using EdgeAI.Infrastructure.Signing;
using EdgeAI.Infrastructure.Storage;
using EdgeAI.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;

namespace EdgeAI.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public const string ConnectionStringName = "EdgeAi";
    /// <summary>The usual ASP.NET Core name, accepted when the one above is not set.</summary>
    public const string DefaultConnectionStringName = "DefaultConnection";

    private static IPackageSigner ResolveSigner(IServiceProvider sp) =>
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SigningOptions>>().Value.Provider.Equals("VaultTransit", StringComparison.OrdinalIgnoreCase)
            ? sp.GetRequiredService<VaultTransitSigner>()
            : sp.GetRequiredService<LocalEcdsaSigner>();

    /// <summary>
    /// Registers persistence and security services. Configuration values are resolved lazily (at first use) so
    /// sources added after registration, such as Vault or a test host's in-memory settings, are honoured.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddPooledDbContextFactory<EdgeAiDbContext>((sp, o) =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var connectionString = configuration.GetConnectionString(ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                connectionString = configuration.GetConnectionString(DefaultConnectionStringName);
            }

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} (or {DefaultConnectionStringName}) is not configured (expected from Vault or the EDGEAI_ConnectionStrings__{ConnectionStringName} environment variable).");
            }

            EdgeAiDbContextOptions.Configure(o, connectionString);
        });
        // One context per scope, rented from the pool and returned when the scope ends.
        services.AddScoped(sp =>
        {
            var context = sp.GetRequiredService<IDbContextFactory<EdgeAiDbContext>>().CreateDbContext();
            context.OrganisationId = sp.GetService<ICurrentActor>()?.OrganisationId;
            return context;
        });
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
        services.AddScoped<ITelemetryStore, TelemetryStore>();
        services.AddScoped<ITelemetryQueryService, TelemetryQueryService>();
        services.AddScoped<IDriftQueryService, DriftQueryService>();
        services.AddSingleton<Application.Evaluations.IModelRunner, Inference.OnnxModelRunner>();
        services.AddSingleton<Application.Connectors.IWebhookSender, WebhookSender>();

        // ---- Object storage: FileSystem (dev/tests) or MinIO; chosen at first use so configuration sources added later apply.
        services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.SectionName);
        services.AddSingleton<FileSystemObjectStorage>();
        services.AddSingleton<MinioObjectStorage>();
        services.AddSingleton<IObjectStorage>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageOptions>>().Value.Provider.Equals("Minio", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<MinioObjectStorage>()
                : sp.GetRequiredService<FileSystemObjectStorage>());

        // ---- Package signing: local ECDSA key (dev/tests) or Vault Transit.
        services.AddOptions<SigningOptions>().BindConfiguration(SigningOptions.SectionName);
        services.AddSingleton<LocalEcdsaSigner>();
        services.AddSingleton<VaultTransitSigner>();
        services.AddSingleton<IPackageSigner>(sp => ResolveSigner(sp));
        services.AddSingleton<ITrustedSigningKeys>(sp => (ITrustedSigningKeys)ResolveSigner(sp));

        // ---- Device CA: local ECDSA CA (dev/tests) or Vault PKI.
        services.AddOptions<AssistantOptions>().BindConfiguration(AssistantOptions.SectionName);
        services.AddSingleton<ClaudeAssistantClient>();
        services.AddSingleton<OpenAiAssistantClient>();
        services.AddSingleton<IAssistantClient>(sp =>
            sp.GetRequiredService<IOptions<AssistantOptions>>().Value.ResolvedProvider == "openai"
                ? sp.GetRequiredService<OpenAiAssistantClient>()
                : sp.GetRequiredService<ClaudeAssistantClient>());

        services.AddOptions<CaOptions>().BindConfiguration(CaOptions.SectionName);
        services.AddSingleton<LocalCertificateAuthority>();
        services.AddSingleton<VaultPkiCertificateAuthority>();
        services.AddSingleton<ICertificateAuthority>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CaOptions>>().Value.Provider.Equals("VaultPki", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<VaultPkiCertificateAuthority>()
                : sp.GetRequiredService<LocalCertificateAuthority>());

        // ---- Device command channel: a mailbox collected over HTTPS, plus the MQTT broker when Mqtt:Enabled is true.
        services.AddOptions<MqttOptions>().BindConfiguration(MqttOptions.SectionName);
        services.AddSingleton<InMemoryCommandPublisher>();
        services.AddSingleton<ICommandMailbox>(sp => sp.GetRequiredService<InMemoryCommandPublisher>());
        services.AddSingleton<BrokerCommandPublisher>();
        services.AddSingleton<MqttCommandPublisher>();
        services.AddSingleton<ICommandPublisher>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MqttOptions>>().Value.Enabled
                ? sp.GetRequiredService<BrokerCommandPublisher>()
                : sp.GetRequiredService<InMemoryCommandPublisher>());
        services.AddSingleton<BrokerStatus>();
        services.AddSingleton<Application.SystemConfig.IBrokerStatus>(sp => sp.GetRequiredService<BrokerStatus>());
        services.AddSingleton<Application.SystemConfig.IDatabaseProbe, DatabaseProbe>();
        services.AddHostedService<MqttDeviceBridge>();
        return services;
    }
}
