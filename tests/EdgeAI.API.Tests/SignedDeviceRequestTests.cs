using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using EdgeAI.Shared.Agent;
using Microsoft.AspNetCore.Hosting;

namespace EdgeAI.API.Tests;

/// <summary>
/// DeviceAuth:SignedRequests, for an installation behind one HTTPS address whose proxy forwards no client certificate
/// (docker-compose.prod.yml): a device proves itself by signing each request with the key of its certificate.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SignedDeviceRequestTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    [DatabaseFact]
    public async Task A_device_that_signs_its_requests_is_known_without_a_client_certificate()
    {
        using var portal = _factory.WithWebHostBuilder(b => b.UseSetting("DeviceAuth:SignedRequests", "true"));
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var other = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var client = portal.CreateClient();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var errors = JsonSerializer.SerializeToUtf8Bytes(new AgentErrorBatch([]), ApiFactory.Json);

        // Signed: the device is the one of the certificate, for a request without and with a body.
        var me = await client.SendAsync(Signed(device, device.Key, HttpMethod.Get, "/api/agent/me", now));
        Assert.True(me.StatusCode == HttpStatusCode.OK, await me.Content.ReadAsStringAsync());
        Assert.Equal(device.DeviceId, (await me.Content.ReadFromJsonAsync<AgentMeResponse>(ApiFactory.Json))!.DeviceId);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Signed(device, device.Key, HttpMethod.Get, "/api/agent/commands?wait=0", now))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Signed(device, device.Key, HttpMethod.Post, "/api/agent/errors", now, errors))).StatusCode);

        // Not signed, or the certificate alone: nobody.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/agent/me")).StatusCode);
        using var onlyCertificate = new HttpRequestMessage(HttpMethod.Get, "/api/agent/me");
        onlyCertificate.Headers.Add(DeviceRequestSignature.CertificateHeader, device.CertificateHeader);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(onlyCertificate)).StatusCode);

        // Signed with another key, for another path, with another body, or too long ago: refused.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Signed(device, other.Key, HttpMethod.Get, "/api/agent/me", now))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Signed(device, device.Key, HttpMethod.Get, "/api/agent/me", now, signedPath: "/api/agent/ping"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Signed(device, device.Key, HttpMethod.Post, "/api/agent/errors", now, errors, signedBody: [1, 2, 3]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Signed(device, device.Key, HttpMethod.Get, "/api/agent/me", now - DeviceRequestSignature.ValidSeconds - 60))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Signed(device, device.Key, HttpMethod.Get, "/api/agent/me", now + DeviceRequestSignature.ValidSeconds + 60))).StatusCode);

        // A revoked certificate stays revoked, however well the request is signed.
        Assert.True((await admin.DeleteAsync($"/api/devices/{other.DeviceId}")).IsSuccessStatusCode);
        var revoked = await client.SendAsync(Signed(other, other.Key, HttpMethod.Get, "/api/agent/me", now));
        Assert.Contains(revoked.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
    }

    [DatabaseFact]
    public async Task Without_the_setting_a_signed_request_is_not_a_proof()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var client = _factory.CreateClient();

        var answer = await client.SendAsync(Signed(device, device.Key, HttpMethod.Get, "/api/agent/me", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

        Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
    }

    private static HttpRequestMessage Signed(EnrolledDevice device, ECDsa key, HttpMethod method, string path, long time, byte[]? body = null, string? signedPath = null, byte[]? signedBody = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
        }

        var text = DeviceRequestSignature.SignedText(method.Method, signedPath ?? path, time, SHA256.HashData(signedBody ?? body ?? []));
        request.Headers.Add(DeviceRequestSignature.CertificateHeader, device.CertificateHeader);
        request.Headers.Add(DeviceRequestSignature.TimeHeader, time.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(DeviceRequestSignature.SignatureHeader, Convert.ToBase64String(key.SignData(text, HashAlgorithmName.SHA256)));
        return request;
    }
}
