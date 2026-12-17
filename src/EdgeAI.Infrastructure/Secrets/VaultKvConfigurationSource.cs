using Microsoft.Extensions.Configuration;
using VaultSharp;
using VaultSharp.V1.AuthMethods;
using VaultSharp.V1.AuthMethods.AppRole;
using VaultSharp.V1.AuthMethods.Token;

namespace EdgeAI.Infrastructure.Secrets;

/// <summary>Settings for reading secrets from HashiCorp Vault KV v2 into IConfiguration.</summary>
public sealed class VaultOptions
{
    public const string SectionName = "Vault";

    /// <summary>When empty, Vault is not used and secrets must come from environment variables.</summary>
    public string Address { get; set; } = string.Empty;
    public string Mount { get; set; } = "secret";
    /// <summary>KV v2 path, e.g. edgeai/dev/api/config.</summary>
    public string Path { get; set; } = string.Empty;
    public string? Token { get; set; }
    public string? RoleId { get; set; }
    public string? SecretId { get; set; }
    /// <summary>Optional file containing the AppRole secret id (never committed).</summary>
    public string? SecretIdFile { get; set; }
}

/// <summary>
/// Loads every key of one KV v2 secret into configuration. Key names use ':' or '__' as section separators
/// (e.g. "Jwt__SigningKey" or "ConnectionStrings:EdgeAi"), matching environment-variable conventions.
/// </summary>
public sealed class VaultKvConfigurationSource(VaultOptions options) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new VaultKvConfigurationProvider(options);
}

public sealed class VaultKvConfigurationProvider(VaultOptions options) : ConfigurationProvider
{
    public override void Load() => LoadAsync().GetAwaiter().GetResult();

    private async Task LoadAsync()
    {
        IAuthMethodInfo auth;
        if (!string.IsNullOrEmpty(options.Token))
        {
            auth = new TokenAuthMethodInfo(options.Token);
        }
        else
        {
            var secretId = options.SecretId;
            if (string.IsNullOrEmpty(secretId) && !string.IsNullOrEmpty(options.SecretIdFile) && File.Exists(options.SecretIdFile))
            {
                secretId = (await File.ReadAllTextAsync(options.SecretIdFile)).Trim();
            }

            if (string.IsNullOrEmpty(options.RoleId) || string.IsNullOrEmpty(secretId))
            {
                throw new InvalidOperationException("Vault: either Token or RoleId + SecretId/SecretIdFile must be configured.");
            }

            auth = new AppRoleAuthMethodInfo(options.RoleId, secretId);
        }

        var client = new VaultClient(new VaultClientSettings(options.Address, auth));
        var secret = await client.V1.Secrets.KeyValue.V2.ReadSecretAsync(options.Path, mountPoint: options.Mount);
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in secret.Data.Data)
        {
            data[key.Replace("__", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal)] = value?.ToString();
        }

        Data = data;
    }
}

public static class VaultConfigurationExtensions
{
    /// <summary>Adds Vault as a configuration source when Vault:Address is set. Must be called after env vars so Vault wins.</summary>
    public static IConfigurationBuilder AddVaultKvIfConfigured(this IConfigurationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var current = builder.Build();
        var options = current.GetSection(VaultOptions.SectionName).Get<VaultOptions>();
        if (options is null || string.IsNullOrWhiteSpace(options.Address))
        {
            return builder;
        }

        return builder.Add(new VaultKvConfigurationSource(options));
    }
}
