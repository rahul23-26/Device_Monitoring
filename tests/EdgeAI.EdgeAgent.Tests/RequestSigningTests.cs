using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using EdgeAI.EdgeAgent.Identity;
using EdgeAI.EdgeAgent.Platform;
using EdgeAI.Shared.Agent;

namespace EdgeAI.EdgeAgent.Tests;

/// <summary>A platform behind one HTTPS address (a deployment portal): the device signs its requests and keeps the address it can reach.</summary>
public sealed class RequestSigningTests : IDisposable
{
    private readonly AgentTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task Every_request_names_the_certificate_and_is_signed_with_its_key_over_method_path_time_and_body()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=DEV-TEST-001, O=EdgeAI Devices", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        var seen = new List<(string Path, string Certificate, long Time, byte[] Signature, byte[] Body)>();
        var platform = new FakeHttpHandler((r, _) =>
        {
            seen.Add((r.RequestUri!.PathAndQuery, r.Headers.GetValues(DeviceRequestSignature.CertificateHeader).Single(),
                long.Parse(r.Headers.GetValues(DeviceRequestSignature.TimeHeader).Single(), System.Globalization.CultureInfo.InvariantCulture),
                Convert.FromBase64String(r.Headers.GetValues(DeviceRequestSignature.SignatureHeader).Single()),
                r.Content is null ? [] : r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var signingKey = ECDsa.Create();
        signingKey.ImportParameters(key.ExportParameters(true));
        using var client = new HttpClient(new RequestSigningHandler(certificate.RawData, signingKey, platform)) { BaseAddress = new Uri("https://portal.example/") };

        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var post = new StringContent("{\"errors\":[]}", Encoding.UTF8, "application/json");
        await client.PostAsync("/api/agent/errors", post);
        await client.GetAsync("/api/agent/commands?wait=20");

        Assert.Equal(["/api/agent/errors", "/api/agent/commands?wait=20"], seen.Select(s => s.Path));
        using var publicKey = certificate.GetECDsaPublicKey()!;
        foreach (var (method, sent) in new[] { ("POST", seen[0]), ("GET", seen[1]) })
        {
            Assert.Equal(Convert.ToBase64String(certificate.RawData), sent.Certificate);
            Assert.InRange(sent.Time, before, before + 30);
            Assert.True(publicKey.VerifyData(DeviceRequestSignature.SignedText(method, sent.Path, sent.Time, SHA256.HashData(sent.Body)), sent.Signature, HashAlgorithmName.SHA256));
            // Another path, another body or another time is not what was signed.
            Assert.False(publicKey.VerifyData(DeviceRequestSignature.SignedText(method, "/api/agent/me", sent.Time, SHA256.HashData(sent.Body)), sent.Signature, HashAlgorithmName.SHA256));
            Assert.False(publicKey.VerifyData(DeviceRequestSignature.SignedText(method, sent.Path, sent.Time, SHA256.HashData([1])), sent.Signature, HashAlgorithmName.SHA256));
            Assert.False(publicKey.VerifyData(DeviceRequestSignature.SignedText(method, sent.Path, sent.Time + 1, SHA256.HashData(sent.Body)), sent.Signature, HashAlgorithmName.SHA256));
        }

        Assert.Equal("{\"errors\":[]}", Encoding.UTF8.GetString(seen[0].Body)); // the body still arrives after it was read for the signature
    }

    [Fact]
    public async Task A_package_the_platform_announces_under_a_name_of_its_own_network_is_fetched_at_the_address_of_this_device()
    {
        var asked = new List<Uri>();
        var platform = new FakeHttpHandler((r, _) =>
        {
            asked.Add(r.RequestUri!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
        });
        using var api = new PlatformApiClient(_kit.OptionsWrapper, new CertificateStore(_kit.OptionsWrapper, AgentTestKit.Logger<CertificateStore>()), AgentTestKit.Logger<PlatformApiClient>(), platform);
        var file = Path.Combine(_kit.Root, "p.edgepkg");

        await api.DownloadToFileAsync("https://backend:7443/api/agent/packages/7/download/content?x=1", file, 0, 0, null, CancellationToken.None);
        await api.DownloadToFileAsync("https://storage.example/bucket/p.edgepkg?signature=abc", file, 0, 0, null, CancellationToken.None);

        Assert.Equal(["https://platform.test/api/agent/packages/7/download/content?x=1", "https://storage.example/bucket/p.edgepkg?signature=abc"], asked.Select(u => u.AbsoluteUri));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(file));
    }
}
