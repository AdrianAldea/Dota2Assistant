using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dota2Assistant.Core.Coach;

public sealed class ClaudeOptions
{
    public const string Section = "Anthropic";

    /// <summary>Your Anthropic API key. Prefer user-secrets or the ANTHROPIC_API_KEY environment variable over appsettings.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Haiku is fast and cheap, which suits short in-game tips.</summary>
    public string Model { get; set; } = "claude-haiku-5-5";

    /// <summary>Room for the answer plus the model's thinking. The prompt asks for short answers.</summary>
    public int MaxTokens { get; set; } = 1500;

    /// <summary>How hard the model thinks: low, medium, high. Low keeps live tips fast. Empty = the model's default.</summary>
    public string? Effort { get; set; } = "low";

    /// <summary>Stronger model for the pre-game plan and post-match review, which are asked once per game.</summary>
    public string PlanModel { get; set; } = "claude-sonnet-5-5";

    public int PlanMaxTokens { get; set; } = 4000;
    public string? PlanEffort { get; set; } = "medium";

    public string BaseUrl { get; set; } = "https://api.anthropic.com/";
    public string ApiVersion { get; set; } = "2023-06-01";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Settings for quick live answers.</summary>
    public LlmCall Fast => new(Model, MaxTokens, Effort);

    /// <summary>Settings for the longer pre-game plan and post-match review.</summary>
    public LlmCall Smart => new(PlanModel, PlanMaxTokens, PlanEffort);
}


/// <summary>Minimal client for the Claude Messages API (POST /v1/messages). No SDK needed.</summary>
public sealed class ClaudeClient(HttpClient http, ClaudeOptions options) : ICoachLlm
{
    public string Provider => "Claude";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public bool IsConfigured => options.IsConfigured;

    public string SetupHint =>
        "No Anthropic API key. Run: dotnet user-secrets set \"Anthropic:ApiKey\" \"sk-ant-...\" --project src/Dota2Assistant.Api " +
        "(or set the ANTHROPIC_API_KEY environment variable) and restart. Or switch Coach:Provider to Ollama to run a free local model.";

    public LlmCall Fast => options.Fast;
    public LlmCall Smart => options.Smart;

    /// <summary>Asks with the fast model (<see cref="ClaudeOptions.Fast"/>) unless <paramref name="call"/> says otherwise.</summary>
    public async Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
    {
        if (!options.IsConfigured)
            throw new InvalidOperationException("No Anthropic API key configured.");

        call ??= options.Fast;
        var output = string.IsNullOrWhiteSpace(call.Effort) ? null : new OutputConfig(call.Effort.Trim().ToLowerInvariant());

        // Serialized up front so the request has a Content-Length (some proxies reject chunked bodies).
        var payload = JsonSerializer.Serialize(
            new MessagesRequest(call.Model, call.MaxTokens, system, [new Message("user", prompt)], output), Json);

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
        {
            Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-api-key", options.ApiKey);
        request.Headers.Add("anthropic-version", options.ApiVersion);

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Claude API returned {(int)response.StatusCode}: {Truncate(body, 300)}");
        }

        var result = await response.Content.ReadFromJsonAsync<MessagesResponse>(Json, ct)
                     ?? throw new InvalidOperationException("Claude API returned an empty response.");

        if (result.StopReason == "refusal")
            throw new HttpRequestException("Claude declined to answer this one. Try again or rephrase.");

        // Thinking blocks come back too; only the text blocks are the answer.
        var text = string.Concat(result.Content.Where(c => c.Type == "text").Select(c => c.Text)).Trim();
        if (text.Length == 0)
            throw new HttpRequestException(result.StopReason == "max_tokens"
                ? "Claude ran out of room before answering. Raise MaxTokens in the Anthropic settings."
                : "Claude returned an empty answer.");
        return text;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private sealed record MessagesRequest(string Model, int MaxTokens, string System, Message[] Messages, OutputConfig? OutputConfig);
    // Sent as output_config.effort: how much the model thinks before answering.
    private sealed record OutputConfig(string Effort);
    private sealed record Message(string Role, string Content);
    private sealed record MessagesResponse(List<ContentBlock> Content, string? StopReason);
    private sealed record ContentBlock(string Type, string? Text);
}
