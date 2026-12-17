using System.Net;

namespace EdgeAI.API.Tests;

[Collection(ApiCollection.Name)]
public sealed class ConsoleHostingTests(TestDatabase db) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("edgeai-console").FullName;

    [DatabaseFact]
    public async Task Console_is_served_for_page_addresses_and_the_api_keeps_its_own()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "index.html"), "<app-root></app-root>");
        await File.WriteAllTextAsync(Path.Combine(_root, "main-ABC.js"), "1");
        using var factory = new ApiFactory(db);
        using var hosted = factory.WithWebHostBuilder(b => b.UseSetting("Console:Root", _root));
        var client = hosted.CreateClient();

        var page = await client.GetAsync("/devices/42");
        Assert.Equal("<app-root></app-root>", await page.Content.ReadAsStringAsync());
        Assert.Equal("no-cache", page.Headers.CacheControl!.ToString());
        Assert.Contains("frame-ancestors 'none'", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/devices/42"))).StatusCode);
        Assert.Contains("immutable", (await client.GetAsync("/main-ABC.js")).Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/old-file.js")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [DatabaseFact]
    public async Task Secrets_can_come_from_files_with_the_name_of_the_setting()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "Bootstrap__AdminEmail"), "from-file@example.test");
        using var factory = new ApiFactory(db);
        using var hosted = factory.WithWebHostBuilder(b => b.UseSetting("SecretsDirectory", _root));
        var configuration = (Microsoft.Extensions.Configuration.IConfiguration)hosted.Services.GetService(typeof(Microsoft.Extensions.Configuration.IConfiguration))!;
        Assert.Equal("from-file@example.test", configuration["Bootstrap:AdminEmail"]);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
