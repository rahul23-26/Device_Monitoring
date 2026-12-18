using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.API.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EdgeAI.API.Tests;

/// <summary>A device certificate is public, so the gateway header must not work from an address on the network.</summary>
public sealed class ForwardedClientCertificateTests
{
    private const string Header = "X-Client-Cert";

    [Theory]
    [InlineData(null)] // in-process test server
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task Header_from_this_machine_is_used(string? remote)
    {
        var context = await RunAsync(remote, trustedProxies: null);
        Assert.NotNull(context.Connection.ClientCertificate);
    }

    [Theory]
    [InlineData("172.20.10.42")]
    [InlineData("::ffff:172.20.10.42")]
    [InlineData("fe80::1")]
    public async Task Header_from_the_network_is_ignored(string remote)
    {
        var context = await RunAsync(remote, trustedProxies: null);
        Assert.Null(context.Connection.ClientCertificate);
    }

    [Fact]
    public async Task Header_from_a_configured_gateway_is_used()
    {
        var context = await RunAsync("::ffff:10.0.0.5", trustedProxies: ["10.0.0.5"]);
        Assert.NotNull(context.Connection.ClientCertificate);
    }

    private static async Task<HttpContext> RunAsync(string? remote, string[]? trustedProxies)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=DEV-1", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);
        context.Request.Headers[Header] = Convert.ToBase64String(certificate.RawData);
        var options = Options.Create(new DeviceAuthOptions { ForwardedCertificateHeader = Header, TrustedProxies = trustedProxies });
        var middleware = new ForwardedClientCertificateMiddleware(_ => Task.CompletedTask, options, NullLogger<ForwardedClientCertificateMiddleware>.Instance);
        await middleware.InvokeAsync(context);
        return context;
    }
}
