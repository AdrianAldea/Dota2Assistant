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

    public int MaxTokens { get; set; } = 300;
    public string BaseUrl { get; set; } = "https://api.anthropic.com/";
    public string ApiVersion { get; set; } = "2023-06-01";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>Minimal client for the Claude Messages API (POST /v1/messages). No SDK needed.</summary>
public sealed class ClaudeClient(HttpClient http, ClaudeOptions options)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public bool IsConfigured => options.IsConfigured;
    public string Model => options.Model;

    public async Task<string> AskAsync(string system, string prompt, CancellationToken ct)
    {
        if (!options.IsConfigured)
            throw new InvalidOperationException("No Anthropic API key configured.");

        // Serialized up front so the request has a Content-Length (some proxies reject chunked bodies).
        var payload = JsonSerializer.Serialize(
            new MessagesRequest(options.Model, options.MaxTokens, system, [new Message("user", prompt)]), Json);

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

        return string.Concat(result.Content.Where(c => c.Type == "text").Select(c => c.Text)).Trim();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private sealed record MessagesRequest(string Model, int MaxTokens, string System, Message[] Messages);
    private sealed record Message(string Role, string Content);
    private sealed record MessagesResponse(List<ContentBlock> Content);
    private sealed record ContentBlock(string Type, string? Text);
}
