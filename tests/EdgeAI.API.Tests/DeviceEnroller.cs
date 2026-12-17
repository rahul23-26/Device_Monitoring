using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EdgeAI.Application.Devices;
using EdgeAI.Shared.Agent;

namespace EdgeAI.API.Tests;

/// <summary>A device enrolled through the real registration endpoint: its key pair, certificate and the server's response.</summary>
public sealed class EnrolledDevice(string deviceCode, ECDsa key, RegisterDeviceResponse response) : IDisposable
{
    public string DeviceCode { get; } = deviceCode;
    public ECDsa Key { get; } = key;
    public RegisterDeviceResponse Response { get; private set; } = response;
    public Guid DeviceId => Response.DeviceId;
    public X509Certificate2 Certificate { get; private set; } = X509Certificate2.CreateFromPem(response.CertificatePem);

    /// <summary>Base64 DER, as a TLS-terminating gateway would forward it.</summary>
    public string CertificateHeader => Convert.ToBase64String(Certificate.RawData);

    public string CreateCsr() => DeviceEnroller.CreateCsr(DeviceCode, Key);

    public void ReplaceCertificate(string certificatePem)
    {
        Certificate.Dispose();
        Certificate = X509Certificate2.CreateFromPem(certificatePem);
    }

    public void Dispose()
    {
        Certificate.Dispose();
        Key.Dispose();
    }
}

public static class DeviceEnroller
{
    public static string CreateCsr(string deviceCode, ECDsa key)
    {
        var request = new CertificateRequest($"CN={deviceCode}, O=EdgeAI Devices", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false));
        return request.CreateSigningRequestPem();
    }

    public static HardwareInfo Hardware(string architecture = "x86_64") => new(architecture, 4, 8192, 65536, "test-gateway");

    public static RegisterDeviceRequest RegisterRequest(string token, string deviceCode, string csr, string classCode = "GATEWAY_X64") =>
        new(token, deviceCode, "Gateway " + deviceCode, classCode, csr, "0.1.0-test", "Linux 6.1 (test)", Hardware(classCode == "GATEWAY_ARM64" ? "aarch64" : "x86_64"));

    public static async Task<EnrollmentTokenCreatedDto> CreateTokenAsync(HttpClient admin, Guid deviceClassId, Guid? groupId = null, int ttlHours = 24, string? description = null)
    {
        var response = await admin.PostAsJsonAsync("/api/devices/enrollment-tokens", new CreateEnrollmentTokenRequest(deviceClassId, groupId, description, ttlHours), ApiFactory.Json);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        return (await response.Content.ReadFromJsonAsync<EnrollmentTokenCreatedDto>(ApiFactory.Json))!;
    }

    public static async Task<EnrolledDevice> RegisterAsync(HttpClient anonymous, string token, string deviceCode, string classCode = "GATEWAY_X64")
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var response = await anonymous.PostAsJsonAsync("/api/devices/register", RegisterRequest(token, deviceCode, CreateCsr(deviceCode, key), classCode), ApiFactory.Json);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var registered = (await response.Content.ReadFromJsonAsync<RegisterDeviceResponse>(ApiFactory.Json))!;
        return new EnrolledDevice(deviceCode, key, registered);
    }

    /// <summary>Enrols a fresh device end to end: token from the admin API, then registration.</summary>
    public static async Task<EnrolledDevice> EnrolAsync(ApiFactory factory, HttpClient admin, Guid deviceClassId, string? deviceCode = null, Guid? groupId = null)
    {
        var token = await CreateTokenAsync(admin, deviceClassId, groupId);
        var classCode = deviceClassId == SyntheticModels.GatewayArm64ClassId ? "GATEWAY_ARM64" : "GATEWAY_X64";
        using var anonymous = factory.CreateClient();
        return await RegisterAsync(anonymous, token.Token, deviceCode ?? UniqueCode(), classCode);
    }

    public static string UniqueCode(string prefix = "gw") => $"{prefix}-{Guid.NewGuid():N}"[..20];

    /// <summary>Client presenting the device certificate the way a gateway forwards it.</summary>
    public static HttpClient DeviceClient(ApiFactory factory, EnrolledDevice device)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiFactory.ClientCertificateHeader, device.CertificateHeader);
        return client;
    }

    public static HttpClient ClientWithCertificate(ApiFactory factory, X509Certificate2 certificate)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ApiFactory.ClientCertificateHeader, Convert.ToBase64String(certificate.RawData));
        return client;
    }

    public static void UseBearer(HttpClient client, string accessToken) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
}
