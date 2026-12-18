using System.Security.Cryptography;
using EdgeAI.Application.Abstractions;
using EdgeAI.Shared.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Signing;

public sealed class SigningOptions
{
    public const string SectionName = "Signing";

    /// <summary>Local (PEM held in Vault KV / env, or a key directory) or VaultTransit.</summary>
    public string Provider { get; set; } = "Local";
    public LocalSigningOptions Local { get; set; } = new();
    public VaultTransitOptions VaultTransit { get; set; } = new();
}

public sealed class LocalSigningOptions
{
    /// <summary>PKCS#8 PEM of the active key. Comes from Vault KV or EDGEAI_Signing__Local__PrivateKeyPem; never from appsettings.</summary>
    public string? PrivateKeyPem { get; set; }
    public string KeyId { get; set; } = "edgeai-signing-v1";
    /// <summary>Optional directory of key files (&lt;keyId&gt;.pem, &lt;keyId&gt;.pub, active). Enables rotation without Vault Transit.</summary>
    public string? KeyDirectory { get; set; }
    /// <summary>Additional trusted public keys (PEM), e.g. retired keys kept for verifying old packages: keyId -> PEM.</summary>
    public Dictionary<string, string> TrustedPublicKeys { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Development only: generate an in-memory key when none is configured.</summary>
    public bool DevelopmentEphemeralKey { get; set; }
}

public sealed class VaultTransitOptions
{
    public string Address { get; set; } = string.Empty;
    public string Mount { get; set; } = "transit";
    public string KeyName { get; set; } = "edgeai-signing";
    public string? Token { get; set; }
    public string? RoleId { get; set; }
    public string? SecretId { get; set; }
    public string? SecretIdFile { get; set; }
}

/// <summary>
/// ECDSA P-256 signer with keys held in memory (loaded from configuration or a key directory). Used by the dev profile
/// and tests; the full profile uses <see cref="VaultTransitSigner"/> so the private key never leaves Vault.
/// </summary>
public sealed class LocalEcdsaSigner : IPackageSigner, ITrustedSigningKeys, IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (ECDsa? Private, string PublicPem, DateTimeOffset? CreatedAt)> _keys = new(StringComparer.Ordinal);
    private readonly LocalSigningOptions _options;
    private readonly ILogger<LocalEcdsaSigner> _logger;
    private readonly TimeProvider _clock;
    private string _activeKeyId;

    public LocalEcdsaSigner(IOptions<SigningOptions> options, IHostEnvironment environment, ILogger<LocalEcdsaSigner> logger, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        _options = options.Value.Local;
        _logger = logger;
        _clock = clock;

        foreach (var (keyId, pem) in _options.TrustedPublicKeys)
        {
            _keys[keyId] = (null, pem, null);
        }

        if (!string.IsNullOrWhiteSpace(_options.KeyDirectory))
        {
            _activeKeyId = LoadDirectory(_options.KeyDirectory);
        }
        else if (!string.IsNullOrWhiteSpace(_options.PrivateKeyPem))
        {
            var key = ECDsa.Create();
            key.ImportFromPem(_options.PrivateKeyPem);
            _keys[_options.KeyId] = (key, EcdsaP256.ExportPublicKeyPem(key), null);
            _activeKeyId = _options.KeyId;
        }
        else if (environment.IsDevelopment() && _options.DevelopmentEphemeralKey)
        {
            var key = EcdsaP256.GenerateKey();
            _activeKeyId = _options.KeyId;
            _keys[_activeKeyId] = (key, EcdsaP256.ExportPublicKeyPem(key), _clock.GetUtcNow());
            _logger.LogWarning("Signing: using an EPHEMERAL development key {KeyId}; packages signed now cannot be verified after a restart", _activeKeyId);
        }
        else
        {
            throw new InvalidOperationException("Signing:Local requires PrivateKeyPem (from Vault) or KeyDirectory, or Signing:Provider=VaultTransit.");
        }
    }

    public Task<string> GetActiveKeyIdAsync(CancellationToken ct) => Task.FromResult(_activeKeyId);

    public Task<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        lock (_lock)
        {
            var key = _keys[_activeKeyId].Private ?? throw new InvalidOperationException($"Active key {_activeKeyId} has no private part.");
            return Task.FromResult(EcdsaP256.Sign(key, data.Span));
        }
    }

    public Task<SigningKeyInfo> RotateAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(_options.KeyDirectory))
            {
                throw new Domain.Exceptions.BusinessRuleException("Key rotation needs Signing:Local:KeyDirectory or Signing:Provider=VaultTransit; a single PEM key cannot be rotated in place.");
            }

            var now = _clock.GetUtcNow();
            // The id is also a file name: no colon, which Windows would store as a hidden stream of another file.
            var keyId = $"{_options.KeyId}-{now:yyyyMMddHHmmss}";
            var key = EcdsaP256.GenerateKey();
            var pub = EcdsaP256.ExportPublicKeyPem(key);
            Directory.CreateDirectory(_options.KeyDirectory);
            File.WriteAllText(Path.Combine(_options.KeyDirectory, keyId + ".pem"), EcdsaP256.ExportPrivateKeyPem(key));
            File.WriteAllText(Path.Combine(_options.KeyDirectory, keyId + ".pub"), pub);
            File.WriteAllText(Path.Combine(_options.KeyDirectory, "active"), keyId);
            _keys[keyId] = (key, pub, now);
            _activeKeyId = keyId;
            _logger.LogInformation("Signing: rotated to key {KeyId}", keyId);
            return Task.FromResult(new SigningKeyInfo(keyId, pub, true, now));
        }
    }

    public Task<IReadOnlyList<SigningKeyInfo>> ListAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            IReadOnlyList<SigningKeyInfo> list = _keys.Select(k => new SigningKeyInfo(k.Key, k.Value.PublicPem, k.Key == _activeKeyId, k.Value.CreatedAt)).OrderByDescending(k => k.IsActive).ThenBy(k => k.KeyId, StringComparer.Ordinal).ToList();
            return Task.FromResult(list);
        }
    }

    public Task<string?> GetPublicKeyPemAsync(string keyId, CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult(_keys.TryGetValue(keyId, out var k) ? k.PublicPem : null);
        }
    }

    private string LoadDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var file in Directory.EnumerateFiles(directory, "*.pem"))
        {
            var keyId = Path.GetFileNameWithoutExtension(file);
            var key = ECDsa.Create();
            key.ImportFromPem(File.ReadAllText(file));
            _keys[keyId] = (key, EcdsaP256.ExportPublicKeyPem(key), File.GetCreationTimeUtc(file));
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.pub"))
        {
            var keyId = Path.GetFileNameWithoutExtension(file);
            if (!_keys.ContainsKey(keyId))
            {
                _keys[keyId] = (null, File.ReadAllText(file), File.GetCreationTimeUtc(file));
            }
        }

        var activeFile = Path.Combine(directory, "active");
        var active = File.Exists(activeFile) ? File.ReadAllText(activeFile).Trim() : null;
        if (active is not null && _keys.TryGetValue(active, out var a) && a.Private is not null)
        {
            return active;
        }

        var withPrivate = _keys.Where(k => k.Value.Private is not null).OrderByDescending(k => k.Value.CreatedAt).Select(k => k.Key).FirstOrDefault();
        if (withPrivate is not null)
        {
            return withPrivate;
        }

        // No private key yet: create the first one. The directory may already hold public keys of another installation
        // (the demo snapshot brings the key its packages were signed with); the new key must not take one of their names.
        var initialKeyId = _options.KeyId;
        for (var n = 2; _keys.ContainsKey(initialKeyId); n++)
        {
            initialKeyId = $"{_options.KeyId}-{n}";
        }

        var created = EcdsaP256.GenerateKey();
        File.WriteAllText(Path.Combine(directory, initialKeyId + ".pem"), EcdsaP256.ExportPrivateKeyPem(created));
        File.WriteAllText(Path.Combine(directory, initialKeyId + ".pub"), EcdsaP256.ExportPublicKeyPem(created));
        File.WriteAllText(activeFile, initialKeyId);
        _keys[initialKeyId] = (created, EcdsaP256.ExportPublicKeyPem(created), _clock.GetUtcNow());
        _logger.LogInformation("Signing: generated initial key {KeyId} in {Directory}", initialKeyId, directory);
        return initialKeyId;
    }

    public void Dispose()
    {
        foreach (var k in _keys.Values)
        {
            k.Private?.Dispose();
        }
    }
}
