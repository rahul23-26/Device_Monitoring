using System.Globalization;
using System.Text.Json;
using EdgeAI.Application.Abstractions;
using Microsoft.Extensions.Options;
using VaultSharp;
using VaultSharp.V1.AuthMethods;
using VaultSharp.V1.AuthMethods.AppRole;
using VaultSharp.V1.AuthMethods.Token;
using VaultSharp.V1.SecretsEngines.Transit;

namespace EdgeAI.Infrastructure.Signing;

/// <summary>
/// Signs with a Vault Transit ecdsa-p256 key: the private key never leaves Vault, every signature is audited there,
/// and rotation creates a new key version while old versions remain available for verification.
/// Key ids are "&lt;keyName&gt;:v&lt;version&gt;" matching Vault's "vault:v&lt;n&gt;:" signature prefix.
/// </summary>
public sealed class VaultTransitSigner : IPackageSigner, ITrustedSigningKeys
{
    private readonly VaultTransitOptions _options;
    private readonly Lazy<IVaultClient> _client;

    public VaultTransitSigner(IOptions<SigningOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.VaultTransit;
        if (string.IsNullOrWhiteSpace(_options.Address))
        {
            throw new InvalidOperationException("Signing:VaultTransit:Address is required when Signing:Provider=VaultTransit.");
        }

        _client = new Lazy<IVaultClient>(CreateClient);
    }

    public async Task<string> GetActiveKeyIdAsync(CancellationToken ct)
    {
        var key = await _client.Value.V1.Secrets.Transit.ReadEncryptionKeyAsync(_options.KeyName, _options.Mount);
        return KeyId(key.Data.LatestVersion);
    }

    public async Task<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var request = new SignRequestOptions
        {
            Base64EncodedInput = Convert.ToBase64String(data.Span),
            HashAlgorithm = TransitHashAlgorithm.SHA2_256,
            MarshalingAlgorithm = MarshalingAlgorithm.asn1, // DER, as cosign expects
        };
        var result = await _client.Value.V1.Secrets.Transit.SignDataAsync(_options.KeyName, request, _options.Mount);
        // Format: vault:v<version>:<base64 DER>
        var parts = result.Data.Signature.Split(':', 3);
        if (parts.Length != 3 || parts[0] != "vault")
        {
            throw new InvalidOperationException("Unexpected Vault Transit signature format.");
        }

        return Convert.FromBase64String(parts[2]);
    }

    public async Task<SigningKeyInfo> RotateAsync(CancellationToken ct)
    {
        await _client.Value.V1.Secrets.Transit.RotateEncryptionKeyAsync(_options.KeyName, _options.Mount);
        var keys = await ListAsync(ct);
        return keys.Single(k => k.IsActive);
    }

    public async Task<IReadOnlyList<SigningKeyInfo>> ListAsync(CancellationToken ct)
    {
        var key = await _client.Value.V1.Secrets.Transit.ReadEncryptionKeyAsync(_options.KeyName, _options.Mount);
        var latest = key.Data.LatestVersion;
        var list = new List<SigningKeyInfo>();
        foreach (var (version, value) in key.Data.Keys)
        {
            var v = int.Parse(version, CultureInfo.InvariantCulture);
            if (v < key.Data.MinimumAvailableVersion)
            {
                continue;
            }

            var (pem, created) = ReadPublicKey(value);
            if (pem is not null)
            {
                list.Add(new SigningKeyInfo(KeyId(v), pem, v == latest, created));
            }
        }

        return list.OrderByDescending(k => k.IsActive).ThenBy(k => k.KeyId, StringComparer.Ordinal).ToList();
    }

    public async Task<string?> GetPublicKeyPemAsync(string keyId, CancellationToken ct) =>
        (await ListAsync(ct)).FirstOrDefault(k => k.KeyId == keyId)?.PublicKeyPem;

    private string KeyId(int version) => $"{_options.KeyName}:v{version.ToString(CultureInfo.InvariantCulture)}";

    private static (string? Pem, DateTimeOffset? Created) ReadPublicKey(object value)
    {
        // Vault returns {"creation_time": "...", "name": "P-256", "public_key": "-----BEGIN PUBLIC KEY-----..."} for asymmetric keys.
        var json = value is JsonElement e ? e : JsonSerializer.SerializeToElement(value);
        if (json.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        var pem = json.TryGetProperty("public_key", out var p) ? p.GetString() : null;
        DateTimeOffset? created = json.TryGetProperty("creation_time", out var c) && DateTimeOffset.TryParse(c.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) ? dt : null;
        return (pem, created);
    }

    private IVaultClient CreateClient()
    {
        IAuthMethodInfo auth;
        if (!string.IsNullOrEmpty(_options.Token))
        {
            auth = new TokenAuthMethodInfo(_options.Token);
        }
        else
        {
            var secretId = _options.SecretId;
            if (string.IsNullOrEmpty(secretId) && !string.IsNullOrEmpty(_options.SecretIdFile) && File.Exists(_options.SecretIdFile))
            {
                secretId = File.ReadAllText(_options.SecretIdFile).Trim();
            }

            if (string.IsNullOrEmpty(_options.RoleId) || string.IsNullOrEmpty(secretId))
            {
                throw new InvalidOperationException("Signing:VaultTransit needs Token or RoleId + SecretId/SecretIdFile.");
            }

            auth = new AppRoleAuthMethodInfo(_options.RoleId, secretId);
        }

        return new VaultClient(new VaultClientSettings(_options.Address, auth));
    }
}
