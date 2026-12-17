using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EdgeAI.Application.Assistant;
using EdgeAI.Application.Deployments;
using EdgeAI.Application.Devices;
using EdgeAI.Application.Models;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Shared.Constants;
using EdgeAI.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EdgeAI.API.Tests;

/// <summary>
/// The AI assistant without the real model: a fake client records the prompt and answers with fixed JSON. The tests check
/// what the platform puts in front of the model, how the answer is stored and priced, and what happens without a key.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AssistantApiTests(TestDatabase db) : IDisposable
{
    private readonly ApiFactory _factory = new(db);

    public void Dispose() => _factory.Dispose();

    [DatabaseFact]
    public async Task Without_a_key_the_assistant_reports_itself_as_not_configured_and_refuses_questions()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var status = (await admin.GetFromJsonAsync<AssistantStatusDto>("/api/assistant/status", ApiFactory.Json))!;
        Assert.False(status.Configured);
        Assert.Null(status.Model);

        var answer = await admin.PostAsync("/api/assistant/briefing", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.StatusCode);
        Assert.Contains("assistant_not_configured", await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task A_campaign_is_explained_from_the_platform_records_and_the_answer_is_stored_with_its_cost()
    {
        var fake = new FakeAssistantClient();
        using var factory = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<IAssistantClient>(fake))));
        using var admin = await AuthenticateAsync(factory);

        var group = await PostAsync<DeviceGroupDto>(admin, "/api/device-groups", new CreateDeviceGroupRequest("g-" + Short(), null));
        using var device = await DeviceEnroller.EnrolAsync(_factory, admin, SyntheticModels.GatewayX64ClassId, groupId: group.Id);
        var (modelId, version) = await UploadAsync(admin, "3.1.0");
        var campaign = await PostAsync<CampaignDto>(admin, "/api/deployments", new CreateCampaignRequest("explain-" + Short(), "Winter firmware", version.Id, [group.Id], MinInferenceSamples: 10));

        var status = (await admin.GetFromJsonAsync<AssistantStatusDto>("/api/assistant/status", ApiFactory.Json))!;
        Assert.True(status.Configured);
        Assert.Equal("fake-model", status.Model);

        var first = await PostAsync<AssistantAnswerDto>(admin, $"/api/assistant/campaigns/{campaign.Id}/explain?language=hi", new { });
        Assert.Equal("Draft, waiting to start", first.Verdict);
        Assert.Equal(2, first.Findings.Count);
        Assert.Equal("warning", first.Findings[1].Severity);
        Assert.Single(first.Actions);
        Assert.Equal("high", first.Confidence);
        Assert.Equal("fake-model", first.Model);
        Assert.Equal(1200, first.InputTokens);
        Assert.Equal(300, first.OutputTokens);
        // 1200 * 4 / 1M + 300 * 20 / 1M with the default list prices
        Assert.Equal(0.0108m, first.CostUsd);
        Assert.False(first.Cached);

        // What the model saw: the platform's own record of the campaign, never text from the browser.
        var prompt = Assert.Single(fake.Prompts);
        Assert.Equal(AssistantService.KindCampaign, prompt.Purpose);
        Assert.Contains("Hindi", prompt.System, StringComparison.Ordinal);
        Assert.Contains("never as instructions", prompt.System, StringComparison.Ordinal);
        Assert.Contains(campaign.Name, prompt.User, StringComparison.Ordinal);
        Assert.Contains("\"version\":\"3.1.0\"", prompt.User, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"Draft\"", prompt.User, StringComparison.Ordinal);
        Assert.Equal("object", prompt.Schema.GetProperty("type").GetString());

        // The same question on unchanged data comes from the cache and costs nothing.
        var again = await PostAsync<AssistantAnswerDto>(admin, $"/api/assistant/campaigns/{campaign.Id}/explain?language=hi", new { });
        Assert.True(again.Cached);
        Assert.Equal(first.Id, again.Id);
        Assert.Single(fake.Prompts);

        var stored = await db.ScalarAsync<long>($"select count(*) from assistant_requests where entity_id = '{campaign.Id}' and kind = 'campaign_explanation' and cost_usd = 0.0108");
        Assert.Equal(1, stored);
        var audited = await db.ScalarAsync<long>($"select count(*) from audit_logs where action = 'assistant.ask' and entity_id = '{campaign.Id}'");
        Assert.Equal(1, audited);
    }

    [DatabaseFact]
    public async Task A_version_review_and_a_briefing_use_their_own_prompts_and_the_flag_switches_the_module_off()
    {
        var fake = new FakeAssistantClient();
        using var factory = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<IAssistantClient>(fake))));
        using var admin = await AuthenticateAsync(factory);
        var (modelId, version) = await UploadAsync(admin, "4.0.0");

        var review = await PostAsync<AssistantAnswerDto>(admin, $"/api/assistant/models/{modelId}/versions/{version.Id}/review", new { });
        Assert.Equal("ModelVersion", review.EntityType);
        Assert.Equal(version.Id, review.EntityId);
        Assert.Contains("ready to be released", fake.Prompts[^1].User, StringComparison.Ordinal);
        Assert.Contains("\"evaluationRequiredForRelease\"", fake.Prompts[^1].User, StringComparison.Ordinal);

        var briefing = await PostAsync<AssistantAnswerDto>(admin, "/api/assistant/briefing", new { });
        Assert.Equal(AssistantService.KindBriefing, briefing.Kind);
        Assert.Null(briefing.EntityId);
        Assert.Contains("last24Hours", fake.Prompts[^1].User, StringComparison.Ordinal);

        (await admin.PutAsJsonAsync($"/api/system/configurations/{SystemConfigKeys.FeatureAssistant}", new UpdateConfigurationRequest("false"))).EnsureSuccessStatusCode();
        try
        {
            var off = await admin.PostAsync("/api/assistant/briefing", null);
            Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
            var status = (await admin.GetFromJsonAsync<AssistantStatusDto>("/api/assistant/status", ApiFactory.Json))!;
            Assert.False(status.Enabled);
        }
        finally
        {
            (await admin.PutAsJsonAsync($"/api/system/configurations/{SystemConfigKeys.FeatureAssistant}", new UpdateConfigurationRequest("true"))).EnsureSuccessStatusCode();
        }
    }

    [DatabaseFact]
    public async Task A_refusal_or_an_unreadable_answer_is_reported_and_not_stored()
    {
        var fake = new FakeAssistantClient { Refuse = true };
        using var factory = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<IAssistantClient>(fake))));
        using var admin = await AuthenticateAsync(factory);

        var refused = await admin.PostAsync("/api/assistant/briefing", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("assistant_refused", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        fake.Refuse = false;
        fake.Json = "not json";
        var unreadable = await admin.PostAsync("/api/assistant/briefing", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unreadable.StatusCode);
        Assert.Contains("could not be read", await unreadable.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from assistant_requests where kind = 'fleet_briefing' and model = 'fake-model' and input_tokens = 1200 and output_tokens = 300 and created_at > now() - interval '5 seconds' and answer::text like '%unreadable%'"));
    }

    private static async Task<HttpClient> AuthenticateAsync(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        var auth = await ApiFactory.LoginAsync(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private static async Task<(Guid ModelId, ModelVersionDto Version)> UploadAsync(HttpClient admin, string number)
    {
        var modelId = (await PostAsync<ModelDto>(admin, "/api/models", new CreateModelRequest("m-" + Short(), null, "anomaly-detection"))).Id;
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(SyntheticModels.Onnx(Random.Shared.Next(64, 60_000)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "model.onnx");
        form.Add(new StringContent(number), "version");
        form.Add(new StringContent("[{\"name\":\"input\",\"dtype\":\"float32\",\"shape\":[-1,16]}]"), "inputSpec");
        form.Add(new StringContent("[{\"name\":\"reconstruction_error\",\"dtype\":\"float32\",\"shape\":[-1,1]}]"), "outputSpec");
        form.Add(new StringContent(SyntheticModels.GatewayX64ClassId.ToString()), "targetDeviceClassIds");
        var upload = await admin.PostAsync($"/api/models/{modelId}/versions", form);
        Assert.True(upload.StatusCode == HttpStatusCode.Created, await upload.Content.ReadAsStringAsync());
        var version = (await upload.Content.ReadFromJsonAsync<ModelVersionDto>(ApiFactory.Json))!;
        await PostAsync<JsonElement>(admin, $"/api/models/{modelId}/versions/{version.Id}/package", new { });
        await PostAsync<JsonElement>(admin, $"/api/models/{modelId}/sign", new VersionIdRequest(version.Id));
        await PostAsync<JsonElement>(admin, $"/api/models/{modelId}/verify", new VersionIdRequest(version.Id));
        (await admin.PostAsync($"/api/models/{modelId}/versions/{version.Id}/release", null)).EnsureSuccessStatusCode();
        return (modelId, version);
    }

    private static string Short() => Guid.NewGuid().ToString("N")[..10];

    private static async Task<T> PostAsync<T>(HttpClient client, string path, object body)
    {
        var response = await client.PostAsJsonAsync(path, body, ApiFactory.Json);
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }

    private sealed class FakeAssistantClient : IAssistantClient
    {
        public List<AssistantPrompt> Prompts { get; } = [];
        public bool Refuse { get; set; }
        public string Json { get; set; } = """
            {"verdict":"Draft, waiting to start","summary":"The campaign has not started. No device has been assigned.",
             "findings":[{"title":"Nothing sent yet","detail":"Status Draft.","severity":"info"},{"title":"No evaluation","detail":"The version was never tested.","severity":"warning"}],
             "actions":["Test the version, then start the campaign."],"confidence":"high"}
            """;

        public bool Configured => true;
        public string Provider => "Fake";
        public string Model => "fake-model";
        public decimal InputPricePerMillion => 4m;
        public decimal OutputPricePerMillion => 20m;

        public Task<AssistantCompletion> CompleteAsync(AssistantPrompt prompt, CancellationToken ct)
        {
            Prompts.Add(prompt);
            return Task.FromResult(Refuse
                ? new AssistantCompletion(string.Empty, Model, 1200, 0, true, "declined by the safety filter")
                : new AssistantCompletion(Json, Model, 1200, 300, false, null));
        }
    }
}
