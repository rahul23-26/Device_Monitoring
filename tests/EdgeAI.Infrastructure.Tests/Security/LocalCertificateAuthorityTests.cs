using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Infrastructure.Security;

namespace EdgeAI.Infrastructure.Tests.Security;

public sealed class LocalCertificateAuthorityTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private readonly X509Certificate2 _ca = LocalCertificateAuthority.CreateCa("CN=Test Device CA, O=EdgeAI", 5, Now);

    public void Dispose() => _ca.Dispose();

    public static string CreateCsr(string cn, ECDsa key)
    {
        var request = new CertificateRequest($"CN={cn}, O=EdgeAI Devices", key, HashAlgorithmName.SHA256);
        return request.CreateSigningRequestPem();
    }

    [Fact]
    public void Issues_client_certificate_that_chains_to_the_ca()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var caKey = _ca.GetECDsaPrivateKey()!;
        var issued = LocalCertificateAuthority.Issue(CreateCsr("gw-0001", key), "gw-0001", TimeSpan.FromDays(90), _ca, caKey, Now);

        using var cert = X509Certificate2.CreateFromPem(issued.CertificatePem);
        Assert.Equal("gw-0001", LocalCertificateAuthority.GetCommonName(cert.SubjectName));
        Assert.Equal(_ca.Subject, cert.Issuer);
        Assert.Equal(64, issued.ThumbprintSha256.Length);
        Assert.Equal(Convert.ToHexStringLower(cert.GetCertHash(HashAlgorithmName.SHA256)), issued.ThumbprintSha256);
        Assert.Equal(Now.AddDays(90), issued.NotAfter);
        Assert.Equal(Now.AddMinutes(-5), issued.NotBefore);
        Assert.Contains(cert.Extensions.OfType<X509EnhancedKeyUsageExtension>(), e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == LocalCertificateAuthority.ClientAuthOid));
        Assert.Contains(cert.Extensions.OfType<X509BasicConstraintsExtension>(), e => !e.CertificateAuthority);

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(_ca.RawData));
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = Now.UtcDateTime.AddDays(1);
        Assert.True(chain.Build(cert), string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation)));

        // The device's key pair matches the certificate.
        using var certKey = cert.GetECDsaPublicKey()!;
        var data = new byte[] { 1, 2, 3 };
        var signature = key.SignData(data, HashAlgorithmName.SHA256);
        Assert.True(certKey.VerifyData(data, signature, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void Rejects_csr_whose_common_name_differs_from_device_code()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var caKey = _ca.GetECDsaPrivateKey()!;
        var ex = Assert.Throws<BusinessRuleException>(() => LocalCertificateAuthority.Issue(CreateCsr("gw-0001", key), "gw-0002", TimeSpan.FromDays(90), _ca, caKey, Now));
        Assert.Equal("csr_subject_mismatch", ex.Code);
    }

    [Fact]
    public void Rejects_malformed_or_tampered_csr()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var caKey = _ca.GetECDsaPrivateKey()!;
        var ex = Assert.Throws<BusinessRuleException>(() => LocalCertificateAuthority.Issue("-----BEGIN CERTIFICATE REQUEST-----\nAAAA\n-----END CERTIFICATE REQUEST-----", "gw-0001", TimeSpan.FromDays(1), _ca, caKey, Now));
        Assert.Equal("invalid_csr", ex.Code);
    }

    [Fact]
    public void Rejects_weak_rsa_keys()
    {
        using var rsa = RSA.Create(1024);
        using var caKey = _ca.GetECDsaPrivateKey()!;
        var csr = new CertificateRequest("CN=gw-0001", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSigningRequestPem();
        var ex = Assert.Throws<BusinessRuleException>(() => LocalCertificateAuthority.Issue(csr, "gw-0001", TimeSpan.FromDays(1), _ca, caKey, Now));
        Assert.Equal("weak_key", ex.Code);
    }

    [Fact]
    public void Certificate_validity_is_capped_by_the_ca()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var caKey = _ca.GetECDsaPrivateKey()!;
        var issued = LocalCertificateAuthority.Issue(CreateCsr("gw-0001", key), "gw-0001", TimeSpan.FromDays(365 * 20), _ca, caKey, Now);
        Assert.True(issued.NotAfter <= new DateTimeOffset(_ca.NotAfter.ToUniversalTime(), TimeSpan.Zero));
    }

    [Fact]
    public void Unique_serial_numbers()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var caKey = _ca.GetECDsaPrivateKey()!;
        var csr = CreateCsr("gw-0001", key);
        var a = LocalCertificateAuthority.Issue(csr, "gw-0001", TimeSpan.FromDays(1), _ca, caKey, Now);
        var b = LocalCertificateAuthority.Issue(csr, "gw-0001", TimeSpan.FromDays(1), _ca, caKey, Now);
        Assert.NotEqual(a.SerialNumber, b.SerialNumber);
        Assert.NotEqual(a.ThumbprintSha256, b.ThumbprintSha256);
        Assert.Equal(32, a.SerialNumber.Length);
    }
}
