using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using EdgeAI.Application.Assistant;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Assistant;

/// <summary>
/// Calls the OpenAI Chat Completions API with the platform's prompt and a strict JSON schema. Used when the configured key is an
/// OpenAI key (sk-proj-... / sk-...) or Assistant:Provider is "openai"; the Claude client is the default for Anthropic keys.
/// </summary>
public sealed class OpenAiAssistantClient : IAssistantClient, IDisposable
{
    public const string DefaultModel = "gpt-4.1-mini";
    private static readonly Uri DefaultEndpoint = new("https://api.openai.com/v1/chat/completions");

    private readonly AssistantOptions _options;
    private readonly ILogger<OpenAiAssistantClient> _logger;
    private readonly HttpClient? _http;
    private readonly string _model;

    public OpenAiAssistantClient(IOptions<AssistantOptions> options, ILogger<OpenAiAssistantClient> logger, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _logger = logger;
        _model = LooksLikeClaudeModel(_options.Model) ? DefaultModel : _options.Model;
        var key = string.IsNullOrWhiteSpace(_options.ApiKey) ? Environment.GetEnvironmentVariable("OPENAI_API_KEY") : _options.ApiKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            _http.Timeout = TimeSpan.FromSeconds(Math.Max(10, _options.TimeoutSeconds));
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
        }
    }

    /// <summary>True when the key has OpenAI's shape and is not an Anthropic key.</summary>
    public static bool IsOpenAiKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Trim().StartsWith("sk-", StringComparison.Ordinal) && !key.Trim().StartsWith("sk-ant-", StringComparison.Ordinal);

    public static bool LooksLikeClaudeModel(string? model) => string.IsNullOrWhiteSpace(model) || model.StartsWith("claude", StringComparison.OrdinalIgnoreCase);

    public bool Configured => _http is not null;
    public string Provider => "OpenAI API";
    public string Model => _model;
    public decimal InputPricePerMillion => _options.InputPricePerMillion;
    public decimal OutputPricePerMillion => _options.OutputPricePerMillion;

    public void Dispose() => _http?.Dispose();

    public async Task<AssistantCompletion> CompleteAsync(AssistantPrompt prompt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (_http is null)
        {
            throw new BusinessRuleException("assistant_not_configured", "The AI assistant has no API key.");
        }

        var body = new JsonObject
        {
            ["model"] = _model,
            ["max_completion_tokens"] = _options.MaxTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = prompt.System },
                new JsonObject { ["role"] = "user", ["content"] = prompt.User }),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "assistant_answer", ["strict"] = true, ["schema"] = StrictSchema(prompt.Schema) },
            },
        };

        HttpResponseMessage response;
        try
        {
            var endpoint = string.IsNullOrWhiteSpace(_options.Endpoint) ? DefaultEndpoint : new Uri(_options.Endpoint);
            response = await _http.PostAsJsonAsync(endpoint, body, ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Assistant: cannot reach the OpenAI API");
            throw new BusinessRuleException("assistant_unreachable", "The platform cannot reach the OpenAI API. Check the outbound network connection.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new BusinessRuleException("assistant_unavailable", "The OpenAI API did not answer in time. Try again in a minute.", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _logger.LogError("Assistant: the OpenAI API rejected the key ({Status})", (int)response.StatusCode);
                throw new BusinessRuleException("assistant_key_rejected", "The OpenAI API rejected the platform's API key. Check Assistant__ApiKey.");
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new ConflictException("The OpenAI API is rate-limiting the platform (or the account has no credit). Try again in a minute.");
            }

            if ((int)response.StatusCode >= 500)
            {
                _logger.LogWarning("Assistant: OpenAI API unavailable ({Status})", (int)response.StatusCode);
                throw new BusinessRuleException("assistant_unavailable", "The OpenAI API is not available right now. Try again in a minute.");
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Assistant: OpenAI request failed ({Status}): {Body}", (int)response.StatusCode, Truncate(text));
                throw new BusinessRuleException("assistant_failed", "The OpenAI API refused the request: " + ErrorMessage(text));
            }

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var model = root.TryGetProperty("model", out var m) ? m.GetString() ?? _model : _model;
            var usage = root.TryGetProperty("usage", out var u) ? u : default;
            var inputTokens = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("prompt_tokens", out var pt) ? pt.GetInt32() : 0;
            var outputTokens = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("completion_tokens", out var ctk) ? ctk.GetInt32() : 0;
            var choice = root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 ? choices[0] : default;
            if (choice.ValueKind != JsonValueKind.Object)
            {
                throw new BusinessRuleException("assistant_bad_answer", "The model returned no answer. Ask again.");
            }

            var message = choice.GetProperty("message");
            if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String)
            {
                _logger.LogWarning("Assistant request {Purpose} refused by {Model}: {Reason}", prompt.Purpose, model, refusal.GetString());
                return new AssistantCompletion(string.Empty, model, inputTokens, outputTokens, true, refusal.GetString());
            }

            var finish = choice.TryGetProperty("finish_reason", out var fr) ? fr.GetString() : null;
            if (finish == "length")
            {
                throw new BusinessRuleException("assistant_bad_answer", "The model's answer was cut off. Ask again.");
            }

            var content = message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? string.Empty : string.Empty;
            _logger.LogInformation("Assistant {Purpose}: {Model}, {In} in, {Out} out", prompt.Purpose, model, inputTokens, outputTokens);
            return new AssistantCompletion(content, model, inputTokens, outputTokens, false, null);
        }
    }

    /// <summary>OpenAI strict mode accepts a subset of JSON schema: every object needs additionalProperties=false and all properties required; minItems/maxItems are dropped.</summary>
    public static JsonNode StrictSchema(JsonElement schema)
    {
        var node = JsonNode.Parse(schema.GetRawText())!;
        Strip(node);
        return node;

        static void Strip(JsonNode node)
        {
            switch (node)
            {
                case JsonObject obj:
                    obj.Remove("minItems");
                    obj.Remove("maxItems");
                    if (obj.TryGetPropertyValue("type", out var type) && type?.GetValue<string>() == "object" && obj["properties"] is JsonObject props)
                    {
                        obj["additionalProperties"] = false;
                        obj["required"] = new JsonArray(props.Select(p => (JsonNode)p.Key).ToArray());
                    }

                    foreach (var child in obj.Select(p => p.Value).Where(v => v is not null).ToList())
                    {
                        Strip(child!);
                    }

                    break;
                case JsonArray arr:
                    foreach (var child in arr.Where(v => v is not null))
                    {
                        Strip(child!);
                    }

                    break;
            }
        }
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var message))
            {
                return message.GetString() ?? Truncate(body);
            }
        }
        catch (JsonException)
        {
        }

        return Truncate(body);
    }

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "…";
}
