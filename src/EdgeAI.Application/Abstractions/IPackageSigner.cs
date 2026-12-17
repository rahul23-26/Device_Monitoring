namespace EdgeAI.Application.Abstractions;

public sealed record SigningKeyInfo(string KeyId, string PublicKeyPem, bool IsActive, DateTimeOffset? CreatedAt);

/// <summary>Produces ECDSA P-256/SHA-256 DER signatures with the active key (Vault Transit or a locally held PEM).</summary>
public interface IPackageSigner
{
    Task<string> GetActiveKeyIdAsync(CancellationToken ct);
    Task<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken ct);

    /// <summary>Creates a new key version; previous keys stay trusted for verification.</summary>
    Task<SigningKeyInfo> RotateAsync(CancellationToken ct);
}

/// <summary>Public keys trusted for package verification (platform side and handed to agents at enrolment).</summary>
public interface ITrustedSigningKeys
{
    Task<IReadOnlyList<SigningKeyInfo>> ListAsync(CancellationToken ct);
    Task<string?> GetPublicKeyPemAsync(string keyId, CancellationToken ct);
}
