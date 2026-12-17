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

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
