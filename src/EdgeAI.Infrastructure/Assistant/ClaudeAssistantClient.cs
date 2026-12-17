using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using EdgeAI.Application.Assistant;
using EdgeAI.Application.Common;
using EdgeAI.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Assistant;

/// <summary>Settings of the AI assistant. The key is never in a file of the repository: it comes from the environment or Vault.</summary>
public sealed class AssistantOptions
{
    public const string SectionName = "Assistant";

    /// <summary>API key (Assistant__ApiKey). Empty: ANTHROPIC_API_KEY / OPENAI_API_KEY from the environment are tried, else the assistant is off.</summary>
    public string ApiKey { get; set; } = string.Empty;
    /// <summary>auto (from the key: sk-ant-... is Anthropic, sk-... is OpenAI), anthropic or openai.</summary>
    public string Provider { get; set; } = "auto";
    /// <summary>claude-opus-5-5 for Anthropic; for OpenAI a Claude model name is replaced by gpt-4.1-mini.</summary>
    public string Model { get; set; } = "claude-opus-5-5";
    /// <summary>OpenAI only: chat-completions URL of a compatible gateway. Empty = api.openai.com.</summary>
    public string Endpoint { get; set; } = string.Empty;
    /// <summary>low, medium or high: how long the model may think. medium answers an operator's question in a few seconds.</summary>
    public string Effort { get; set; } = "medium";
    public int MaxTokens { get; set; } = 4096;
    public int TimeoutSeconds { get; set; } = 90;
    /// <summary>List prices in USD per million tokens, for the cost shown next to every answer (Claude Opus 5.5 by default; set them for another model).</summary>
    public decimal InputPricePerMillion { get; set; } = 4m;
    public decimal OutputPricePerMillion { get; set; } = 20m;

    /// <summary>The provider that will serve requests: the configured one, else the one the key belongs to.</summary>
    public string ResolvedProvider
    {
        get
        {
            var p = Provider?.Trim().ToLowerInvariant();
            if (p is "anthropic" or "claude")
            {
                return "anthropic";
            }

            if (p is "openai")
            {
                return "openai";
            }

            var key = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey;
            if (key is null && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENAI_API_KEY")) && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")))
            {
                return "openai";
            }

            return OpenAiAssistantClient.IsOpenAiKey(key) ? "openai" : "anthropic";
        }
    }
}

/// <summary>Calls the Claude API with the platform's prompt and returns the JSON the model wrote for the given schema.</summary>
public sealed class ClaudeAssistantClient : IAssistantClient, IDisposable
{
    private readonly AssistantOptions _options;
    private readonly ILogger<ClaudeAssistantClient> _logger;
    private readonly AnthropicClient? _client;

    public ClaudeAssistantClient(IOptions<AssistantOptions> options, ILogger<ClaudeAssistantClient> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _logger = logger;
        var key = string.IsNullOrWhiteSpace(_options.ApiKey) ? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") : _options.ApiKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            _client = new AnthropicClient { ApiKey = key.Trim(), Timeout = TimeSpan.FromSeconds(Math.Max(10, _options.TimeoutSeconds)) };
        }
    }

    public bool Configured => _client is not null;
    public string Provider => "Anthropic Claude API";

    public void Dispose() => _client?.Dispose();
    public string Model => _options.Model;
    public decimal InputPricePerMillion => _options.InputPricePerMillion;
    public decimal OutputPricePerMillion => _options.OutputPricePerMillion;

    public async Task<AssistantCompletion> CompleteAsync(AssistantPrompt prompt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (_client is null)
        {
            throw new BusinessRuleException("assistant_not_configured", "The AI assistant has no API key.");
        }

        var schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(prompt.Schema.GetRawText())!;
        var parameters = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = _options.MaxTokens,
            System = prompt.System,
            Messages = [new BetaUserMessageParam { Content = prompt.User }],
            OutputConfig = new BetaOutputConfig
            {
                Effort = ParseEffort(_options.Effort),
                Format = new BetaJsonOutputFormat { Schema = schema },
            },
            // A refusal in a category with a recommended fallback model is answered by that model inside the same call.
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
        };

        try
        {
            var response = await _client.Beta.Messages.Create(parameters, cancellationToken: ct);
            var model = response.Model.ToString() ?? _options.Model;
            if (response.StopReason?.ToString() == "refusal")
            {
                var reason = response.StopDetails?.Explanation;
                _logger.LogWarning("Assistant request {Purpose} refused by {Model}: {Reason}", prompt.Purpose, model, reason);
                return new AssistantCompletion(string.Empty, model, response.Usage.InputTokens, response.Usage.OutputTokens, true, reason);
            }

            var text = string.Concat(response.Content.Select(b => b.TryPickText(out BetaTextBlock? t) ? t.Text : string.Empty));
            if (response.StopReason?.ToString() == "max_tokens")
            {
                throw new BusinessRuleException("assistant_bad_answer", "The model's answer was cut off. Ask again.");
            }

            _logger.LogInformation("Assistant {Purpose}: {Model}, {In} in, {Out} out", prompt.Purpose, model, response.Usage.InputTokens, response.Usage.OutputTokens);
            return new AssistantCompletion(text, model, response.Usage.InputTokens, response.Usage.OutputTokens, false, null);
        }
        catch (AnthropicUnauthorizedException ex)
        {
            _logger.LogError(ex, "Assistant: the API key was rejected");
            throw new BusinessRuleException("assistant_key_rejected", "The Claude API rejected the platform's API key. Check Assistant__ApiKey.", ex);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw new ConflictException("The Claude API is rate-limiting the platform. Try again in a minute.", ex);
        }
        catch (Anthropic5xxException ex)
        {
            _logger.LogWarning(ex, "Assistant: Claude API unavailable");
            throw new BusinessRuleException("assistant_unavailable", "The Claude API is not available right now. Try again in a minute.", ex);
        }
        catch (AnthropicApiException ex)
        {
            _logger.LogError(ex, "Assistant: request failed");
            throw new BusinessRuleException("assistant_failed", "The Claude API refused the request: " + ex.Message, ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Assistant: cannot reach the Claude API");
            throw new BusinessRuleException("assistant_unreachable", "The platform cannot reach the Claude API. Check the outbound network connection.", ex);
        }
    }

    private static Effort ParseEffort(string value) => value?.Trim().ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "high" => Effort.High,
        _ => Effort.Medium,
    };
}
