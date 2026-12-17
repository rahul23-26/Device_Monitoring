using System.Security.Cryptography.X509Certificates;

namespace EdgeAI.Application.Abstractions;

/// <summary>A client certificate issued for a device (PEM, plus the fields recorded in device_certificates).</summary>
public sealed record IssuedCertificate(
    string CertificatePem,
    string CaChainPem,
    string SerialNumber,
    string ThumbprintSha256,
    string Subject,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter);

/// <summary>
/// Issues device client certificates from a CSR. The dev profile uses a locally held ECDSA CA; the full profile
/// uses Vault PKI so the CA key never leaves Vault. Both validate that the CSR's CN equals the device code.
/// </summary>
public interface ICertificateAuthority
{
    Task<IssuedCertificate> IssueFromCsrAsync(string csrPem, string expectedCommonName, TimeSpan ttl, CancellationToken ct);

    /// <summary>PEM chain handed to agents so they can verify the platform's TLS endpoints and pin the issuer.</summary>
    Task<string> GetCaChainPemAsync(CancellationToken ct);

    /// <summary>Issuer certificate(s) that device client certificates must chain to.</summary>
    Task<IReadOnlyList<X509Certificate2>> GetTrustedIssuersAsync(CancellationToken ct);
}
