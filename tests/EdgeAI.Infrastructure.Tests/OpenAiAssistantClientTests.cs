using System.Net;
using System.Text.Json;
using EdgeAI.Application.Assistant;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Infrastructure.Assistant;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Tests;

public sealed class OpenAiAssistantClientTests
{
    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {"type":"object","properties":{"verdict":{"type":"string"},"findings":{"type":"array","maxItems":6,"items":{"type":"object","properties":{"title":{"type":"string"}},"required":["title"],"additionalProperties":false}}},"required":["verdict","findings"],"additionalProperties":false}
        """).RootElement;

    [Fact]
    public void The_provider_follows_the_key_prefix_unless_configured()
    {
        Assert.Equal("openai", new AssistantOptions { ApiKey = "sk-proj-abc" }.ResolvedProvider);
        Assert.Equal("openai", new AssistantOptions { ApiKey = "sk-abc" }.ResolvedProvider);
        Assert.Equal("anthropic", new AssistantOptions { ApiKey = "sk-ant-abc" }.ResolvedProvider);
        Assert.Equal("anthropic", new AssistantOptions { ApiKey = "sk-proj-abc", Provider = "anthropic" }.ResolvedProvider);
        Assert.Equal("openai", new AssistantOptions { ApiKey = "sk-ant-abc", Provider = "openai" }.ResolvedProvider);
    }

    [Fact]
    public void Strict_schema_drops_array_bounds_and_requires_every_property()
    {
        var strict = OpenAiAssistantClient.StrictSchema(Schema).ToJsonString();
        Assert.DoesNotContain("maxItems", strict, StringComparison.Ordinal);
        Assert.Contains("\"additionalProperties\":false", strict, StringComparison.Ordinal);
        Assert.Contains("\"required\":[\"verdict\",\"findings\"]", strict, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_chat_completion_is_sent_with_the_schema_and_its_answer_and_usage_are_returned()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """
            {"model":"gpt-4.1-mini-2025-04-14","choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{\"verdict\":\"ok\",\"findings\":[]}"}}],"usage":{"prompt_tokens":120,"completion_tokens":30}}
            """));
        using var client = new OpenAiAssistantClient(Options.Create(new AssistantOptions { ApiKey = "sk-proj-test", Model = "claude-opus-5-5" }), NullLogger<OpenAiAssistantClient>.Instance, handler);
        Assert.True(client.Configured);
        Assert.Equal("gpt-4.1-mini", client.Model);
        Assert.Equal("OpenAI API", client.Provider);

        var completion = await client.CompleteAsync(new AssistantPrompt("system text", "user text", Schema, "test"), CancellationToken.None);

        Assert.False(completion.Refused);
        Assert.Equal("{\"verdict\":\"ok\",\"findings\":[]}", completion.Json);
        Assert.Equal("gpt-4.1-mini-2025-04-14", completion.Model);
        Assert.Equal(120, completion.InputTokens);
        Assert.Equal(30, completion.OutputTokens);
        var sent = handler.LastBody!;
        Assert.Equal("Bearer sk-proj-test", handler.LastAuthorization);
        Assert.Contains("\"model\":\"gpt-4.1-mini\"", sent, StringComparison.Ordinal);
        Assert.Contains("\"strict\":true", sent, StringComparison.Ordinal);
        Assert.Contains("system text", sent, StringComparison.Ordinal);
        Assert.Contains("user text", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Errors_of_the_api_become_platform_errors()
    {
        var unauthorized = new StubHandler(_ => Json(HttpStatusCode.Unauthorized, """{"error":{"message":"Incorrect API key"}}"""));
        using var rejected = new OpenAiAssistantClient(Options.Create(new AssistantOptions { ApiKey = "sk-proj-bad" }), NullLogger<OpenAiAssistantClient>.Instance, unauthorized);
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => rejected.CompleteAsync(new AssistantPrompt("s", "u", Schema, "t"), CancellationToken.None));
        Assert.Equal("assistant_key_rejected", ex.Code);

        var limited = new StubHandler(_ => Json(HttpStatusCode.TooManyRequests, """{"error":{"message":"quota"}}"""));
        using var busy = new OpenAiAssistantClient(Options.Create(new AssistantOptions { ApiKey = "sk-proj-x" }), NullLogger<OpenAiAssistantClient>.Instance, limited);
        await Assert.ThrowsAsync<ConflictException>(() => busy.CompleteAsync(new AssistantPrompt("s", "u", Schema, "t"), CancellationToken.None));

        var refusing = new StubHandler(_ => Json(HttpStatusCode.OK, """{"model":"m","choices":[{"finish_reason":"stop","message":{"role":"assistant","refusal":"I cannot help with that."}}],"usage":{"prompt_tokens":1,"completion_tokens":1}}"""));
        using var refused = new OpenAiAssistantClient(Options.Create(new AssistantOptions { ApiKey = "sk-proj-x" }), NullLogger<OpenAiAssistantClient>.Instance, refusing);
        var answer = await refused.CompleteAsync(new AssistantPrompt("s", "u", Schema, "t"), CancellationToken.None);
        Assert.True(answer.Refused);
        Assert.Equal("I cannot help with that.", answer.RefusalReason);

        using var unconfigured = new OpenAiAssistantClient(Options.Create(new AssistantOptions { ApiKey = "" }), NullLogger<OpenAiAssistantClient>.Instance, refusing);
        Assert.False(unconfigured.Configured);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public string? LastBody { get; private set; }
        public string? LastAuthorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            LastAuthorization = request.Headers.Authorization?.ToString();
            return respond(request);
        }
    }
}
