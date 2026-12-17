using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.EdgeAgent.Platform;

namespace EdgeAI.EdgeAgent.Tests;

public sealed class ServerTrustTests : IDisposable
{
    private const SslPolicyErrors UnknownIssuer = SslPolicyErrors.RemoteCertificateChainErrors;
    private readonly X509Certificate2 _ca;
    private readonly X509Certificate2 _server;
    private readonly X509Certificate2 _device;

    public ServerTrustTests()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Test CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        _ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _server = Issue("1.3.6.1.5.5.7.3.1");
        _device = Issue("1.3.6.1.5.5.7.3.2");
    }

    [Fact]
    public void Server_certificate_from_the_private_ca_is_trusted_only_for_its_own_name()
    {
        Assert.True(ServerTrust.IsTrusted(_server, null, UnknownIssuer, [_ca]));
        Assert.False(ServerTrust.IsTrusted(_server, null, UnknownIssuer | SslPolicyErrors.RemoteCertificateNameMismatch, [_ca]));
        Assert.False(ServerTrust.IsTrusted(_server, null, UnknownIssuer, []));
        Assert.False(ServerTrust.IsTrusted(null, null, SslPolicyErrors.RemoteCertificateNotAvailable, [_ca]));
    }

    [Fact]
    public void A_device_certificate_cannot_be_used_to_pose_as_the_platform() =>
        Assert.False(ServerTrust.IsTrusted(_device, null, UnknownIssuer, [_ca]));

    [Fact]
    public void A_publicly_trusted_certificate_still_works_after_enrolment() =>
        Assert.True(ServerTrust.IsTrusted(_server, null, SslPolicyErrors.None, [_ca]));

    private X509Certificate2 Issue(string usage)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=leaf", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(usage)], false));
        return request.Create(_ca, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(10), RandomNumberGenerator.GetBytes(16));
    }

    public void Dispose()
    {
        _ca.Dispose();
        _server.Dispose();
        _device.Dispose();
    }
}
