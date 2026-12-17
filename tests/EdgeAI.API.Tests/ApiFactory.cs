using System.Net.Http.Headers;
using System.Net.Http.Json;
using EdgeAI.Application.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace EdgeAI.API.Tests;

/// <summary>Boots the real API against the shared test database with migrations, seeds and a bootstrap admin.</summary>
public sealed class ApiFactory(TestDatabase db, int loginPerMinute = 100) : WebApplicationFactory<Program>
{
    public static readonly System.Text.Json.JsonSerializerOptions Json = EdgeAI.Application.Common.JsonDefaults.Options;

    public const string AdminUser = "admin";
    public const string AdminPassword = "Admin-Password-1234";
    public const string SigningKey = "test-signing-key-test-signing-key-test-signing-key";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:EdgeAi"] = db.ConnectionString,
                ["Jwt:SigningKey"] = SigningKey,
                ["Jwt:DevelopmentEphemeralKey"] = "false",
                ["Database:MigrateOnStartup"] = "true",
                ["Database:SeedOnStartup"] = "true",
                ["Bootstrap:AdminUsername"] = AdminUser,
                ["Bootstrap:AdminPassword"] = AdminPassword,
                ["RateLimiting:LoginPerMinute"] = loginPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RateLimiting:GlobalPerMinute"] = "10000",
                ["Vault:Address"] = "",
            });
        });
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
