using System.Net;

namespace EdgeAI.API.Tests;

[Collection(ApiCollection.Name)]
public sealed class AgentDownloadsTests(TestDatabase db) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("edgeai-downloads").FullName;

    // Anything not in the folder falls through to the API, which asks for a sign-in like for every unknown address.
    [DatabaseFact]
    public async Task Agent_packages_are_offered_without_a_sign_in_and_nothing_else_is()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "agents.json"), """{"windows":"edgeai-agent-windows-x64.zip"}""");
        await File.WriteAllBytesAsync(Path.Combine(_root, "edgeai-agent-windows-x64.zip"), [0x50, 0x4B, 0x05, 0x06]);
        await File.WriteAllTextAsync(Path.Combine(_root, "notes.secret"), "not for devices");
        using var factory = new ApiFactory(db);
        using var hosted = factory.WithWebHostBuilder(b => b.UseSetting("Downloads:Root", _root));
        var client = hosted.CreateClient();

        var list = await client.GetAsync("/downloads/agents.json");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("application/json", list.Content.Headers.ContentType!.MediaType);
        Assert.Contains("edgeai-agent-windows-x64.zip", await list.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("no-cache", list.Headers.CacheControl!.ToString());
        Assert.Equal("nosniff", list.Headers.GetValues("X-Content-Type-Options").Single());

        var package = await client.GetAsync("/downloads/edgeai-agent-windows-x64.zip");
        Assert.Equal(HttpStatusCode.OK, package.StatusCode);
        Assert.Equal("application/x-zip-compressed", package.Content.Headers.ContentType!.MediaType);
        Assert.Equal(4, (await package.Content.ReadAsByteArrayAsync()).Length);

        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/downloads/notes.secret")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/downloads/missing.zip")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/downloads/..%2Fappsettings.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/devices")).StatusCode);
    }

    [DatabaseFact]
    public async Task Nothing_is_offered_without_the_setting()
    {
        using var factory = new ApiFactory(db);
        var client = factory.CreateClient();
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/downloads/agents.json")).StatusCode);
    }

    [DatabaseFact]
    public async Task A_missing_folder_does_not_stop_the_platform()
    {
        using var factory = new ApiFactory(db);
        using var hosted = factory.WithWebHostBuilder(b => b.UseSetting("Downloads:Root", Path.Combine(_root, "not-there")));
        var client = hosted.CreateClient();
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/downloads/agents.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
