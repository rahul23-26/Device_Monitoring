using System.Net.Http.Headers;
using System.Net.Http.Json;
using EdgeAI.Application.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace EdgeAI.API.Tests;

/// <summary>Boots the real API against the shared test database with migrations, seeds and a bootstrap admin.</summary>
public sealed class ApiFactory(TestDatabase db, int loginPerMinute = 100, int? mqttPort = null, string? connectionString = null) : WebApplicationFactory<Program>
{
    public static readonly System.Text.Json.JsonSerializerOptions Json = EdgeAI.Application.Common.JsonDefaults.Options;

    public const string AdminUser = "admin";
    public const string AdminPassword = "Admin-Password-1234";
    public const string SigningKey = "test-signing-key-test-signing-key-test-signing-key";
    /// <summary>Tests present device certificates through the gateway header instead of a TLS handshake (TestServer has no TLS).</summary>
    public const string ClientCertificateHeader = "X-Client-Cert";

    /// <summary>Per-factory scratch directory for object storage and signing keys (deleted on dispose).</summary>
    public string ScratchRoot { get; } = Path.Combine(Path.GetTempPath(), "edgeai-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:EdgeAi"] = connectionString ?? db.ConnectionString, // its own database for tests that take it away
                ["Jwt:SigningKey"] = SigningKey,
                ["Jwt:DevelopmentEphemeralKey"] = "false",
                ["Database:MigrateOnStartup"] = "true",
                ["Database:SeedOnStartup"] = "true",
                ["Bootstrap:AdminUsername"] = AdminUser,
                ["Bootstrap:AdminPassword"] = AdminPassword,
                ["RateLimiting:LoginPerMinute"] = loginPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RateLimiting:GlobalPerMinute"] = "10000",
                ["Vault:Address"] = "",
                ["Storage:Provider"] = "FileSystem",
                ["Storage:FileSystem:Root"] = Path.Combine(ScratchRoot, "storage"),
                ["Signing:Provider"] = "Local",
                ["Signing:Local:KeyDirectory"] = Path.Combine(ScratchRoot, "keys"),
                ["Signing:Local:KeyId"] = "test-signing-v1",
                ["Ca:Provider"] = "Local",
                ["Ca:Local:KeyDirectory"] = Path.Combine(ScratchRoot, "ca"),
                ["Ca:Local:GenerateIfMissing"] = "true",
                ["DeviceAuth:ForwardedCertificateHeader"] = ClientCertificateHeader,
                ["Mqtt:Enabled"] = mqttPort is null ? "false" : "true",
                ["Mqtt:Host"] = "127.0.0.1",
                ["Mqtt:Port"] = mqttPort?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "8883",
                ["Mqtt:Tls"] = "false", // the broker of the tests runs in this process
                ["Workers:Enabled"] = "false", // tests drive TickAsync/SweepOfflineAsync themselves
                ["Agent:ApiBaseUrl"] = "http://localhost",
                ["Agent:MqttHost"] = "mqtt.test.local",
                ["Agent:MqttPort"] = "8883",
                ["RateLimiting:EnrollmentPerMinute"] = "1000",
            });
        });
    }

    /// <summary>Most tests act as one person; those about approval switch it on themselves.</summary>
    protected override Microsoft.Extensions.Hosting.IHost CreateHost(Microsoft.Extensions.Hosting.IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        db.ScalarAsync<int>("update system_configurations set value = 'false' where key = 'approval.deployments_required' returning 1", connectionString).GetAwaiter().GetResult();
        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(ScratchRoot))
        {
            try
            {
                Directory.Delete(ScratchRoot, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    public static async Task<AuthResponse> LoginAsync(HttpClient client, string username = AdminUser, string password = AdminPassword)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(username, password));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string username = AdminUser, string password = AdminPassword)
    {
        var client = CreateClient();
        var auth = await LoginAsync(client, username, password);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<TestDatabase>
{
    public const string Name = "api";
}
