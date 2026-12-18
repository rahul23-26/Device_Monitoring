using System.Net;
using System.Net.Http.Json;
using EdgeAI.Application.Common;
using EdgeAI.Application.Registry;
using EdgeAI.Shared.Agent;

namespace EdgeAI.API.Tests;

/// <summary>Problems a device reports (POST /api/agent/errors) in the Error Center: opened, counted, and closed when the agent fixed them.</summary>
[Collection(ApiCollection.Name)]
public sealed class AgentErrorsApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    [DatabaseFact]
    public async Task Problems_of_a_device_are_opened_counted_and_closed_when_the_agent_fixed_them()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync();
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId);
        using var agent = DeviceEnroller.DeviceClient(_factory, device);
        var now = DateTimeOffset.UtcNow;
        AgentErrorReport Disk(int count, string severity = "Warning", bool fixedIt = false, string? fix = null) =>
            new("device.disk", "device.disk_low", "Device", severity, "Disk C: is almost full: 3.0% free.", "Data folder of the agent: C:\\edgeai-agent\\data (120 MB)", now.AddMinutes(-5), now, count, fixedIt, fix);

        // Happened twice, reported in one batch: one open error, both counted, the worse severity kept.
        Assert.Equal(HttpStatusCode.NoContent, (await agent.PostAsJsonAsync("/api/agent/errors", new AgentErrorBatch([Disk(2), Disk(1, "Error")]), ApiFactory.Json)).StatusCode);
        var open = Assert.Single(await ErrorsAsync(admin, device.DeviceId, "device.disk_low"));
        Assert.Equal(("Open", 3L, "Error", "device.disk", "Device", false), (open.Resolution, open.Occurrences, open.Severity, open.Component, open.Category, open.FixedAutomatically));
        Assert.Equal(device.DeviceId, open.DeviceId);
        Assert.StartsWith("Data folder of the agent", open.OriginalError, StringComparison.Ordinal);

        // The agent freed space: the same error is closed, by nobody, and says what the agent did.
        Assert.Equal(HttpStatusCode.NoContent, (await agent.PostAsJsonAsync("/api/agent/errors", new AgentErrorBatch([Disk(0, fixedIt: true, fix: "the agent removed 120 MB of its own old files")]), ApiFactory.Json)).StatusCode);
        var closed = Assert.Single(await ErrorsAsync(admin, device.DeviceId, "device.disk_low"));
        Assert.Equal((open.Id, "Resolved", 3L, true), (closed.Id, closed.Resolution, closed.Occurrences, closed.FixedAutomatically));
        Assert.NotNull(closed.ResolvedAt);
        Assert.Equal("Disk C: is almost full: 3.0% free. Fixed automatically: the agent removed 120 MB of its own old files", closed.Message);

        // A crash the supervisor recovered from is closed at once; the next one of the same day is counted on it.
        var crash = new AgentErrorReport("agent.supervisor", "agent.crashed", "Runtime", "Error", "The agent stopped unexpectedly (exit code 0xE0434352).", "Last lines of the log", now, now, 1, true, "the supervisor started it again after 10 s");
        await agent.PostAsJsonAsync("/api/agent/errors", new AgentErrorBatch([crash]), ApiFactory.Json);
        await agent.PostAsJsonAsync("/api/agent/errors", new AgentErrorBatch([crash]), ApiFactory.Json);
        var crashes = Assert.Single(await ErrorsAsync(admin, device.DeviceId, "agent.crashed"));
        Assert.Equal(("Resolved", 2L, true), (crashes.Resolution, crashes.Occurrences, crashes.FixedAutomatically));

        // What a device says is cleaned: names and codes to a safe alphabet, unknown words to defaults, no times in the future.
        var odd = new AgentErrorReport("Windows System", "Windows.System.Service Control Manager.7034", "Nonsense", "Loud", "  The\r\nservice stopped  ", null, now.AddDays(1), now.AddDays(1), 5);
        await agent.PostAsJsonAsync("/api/agent/errors", new AgentErrorBatch([odd]), ApiFactory.Json);
        var cleaned = Assert.Single(await ErrorsAsync(admin, device.DeviceId, "windows.system.service_control_manager.7034"));
        Assert.Equal(("windows_system", "Unknown", "Error", "The  service stopped", 5L), (cleaned.Component, cleaned.Category, cleaned.Severity, cleaned.Message, cleaned.Occurrences));
        Assert.True(cleaned.LastOccurredAt <= DateTimeOffset.UtcNow.AddSeconds(5));

        // A person who resolves an error is named: that is not "fixed automatically".
        var byHand = await admin.PutAsJsonAsync($"/api/errors/device/{cleaned.Id}/resolution", new SetResolutionRequest("Resolved"), ApiFactory.Json);
        Assert.False((await byHand.Content.ReadFromJsonAsync<PlatformErrorDto>(ApiFactory.Json))!.FixedAutomatically);

        // Limits and who may call.
        var tooMany = new AgentErrorBatch([.. Enumerable.Range(0, 101).Select(i => Disk(1) with { Code = $"agent.test.{i}" })]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await agent.PostAsJsonAsync("/api/agent/errors", tooMany, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.PostAsJsonAsync("/api/agent/errors", new AgentErrorBatch([Disk(1)]), ApiFactory.Json)).StatusCode);
        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/agent/errors", new AgentErrorBatch([Disk(1)]), ApiFactory.Json)).StatusCode);
    }

    private static async Task<IReadOnlyList<PlatformErrorDto>> ErrorsAsync(HttpClient admin, Guid deviceId, string code)
    {
        var page = (await admin.GetFromJsonAsync<PagedResult<PlatformErrorDto>>($"/api/errors?deviceId={deviceId}&kind=device&pageSize=100", ApiFactory.Json))!;
        return [.. page.Items.Where(e => e.ErrorCode == code)];
    }
}
