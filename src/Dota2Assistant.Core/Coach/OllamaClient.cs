using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Dota2Assistant.Core.Coach;

public sealed class OllamaOptions
{
    public const string Section = "Ollama";

    public string BaseUrl { get; set; } = "http://localhost:11434/";

    /// <summary>Model for quick live answers. Download it once with: ollama pull qwen3:8b</summary>
    public string Model { get; set; } = "qwen3:8b";

    /// <summary>Model for the game plan and match review. Same as <see cref="Model"/> unless you pull a bigger one.</summary>
    public string? PlanModel { get; set; }

    public int MaxTokens { get; set; } = 400;
    public int PlanMaxTokens { get; set; } = 900;

    /// <summary>Let the model think before answering. Better answers, but several times slower. Off by default.</summary>
    public bool Think { get; set; }

    /// <summary>How long the model stays loaded in video memory after a question, e.g. "30m". Keeps answers fast during a game.</summary>
    public string KeepAlive { get; set; } = "30m";
}

/// <summary>Minimal client for a local Ollama server (POST /api/chat). Free, and nothing leaves your PC.</summary>
public sealed partial class OllamaClient(HttpClient http, OllamaOptions options) : ICoachLlm
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Provider => "Ollama";

    // There is no key to check; whether Ollama runs is found out on the first question.
    public bool IsConfigured => true;
    public string SetupHint => "";

    public LlmCall Fast => new(options.Model, options.MaxTokens, null);
    public LlmCall Smart => new(string.IsNullOrWhiteSpace(options.PlanModel) ? options.Model : options.PlanModel, options.PlanMaxTokens, null);

    public async Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
    {
        call ??= Fast;
        var payload = JsonSerializer.Serialize(new ChatRequest(
            call.Model,
            [new Message("system", system), new Message("user", prompt)],
            Stream: false,
            Think: options.Think,
            KeepAlive: options.KeepAlive,
            new ChatOptions(call.MaxTokens)), Json);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json"),
        };

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException(
                $"Ollama is not reachable at {http.BaseAddress}. Start Ollama (it runs in the system tray) and try again. ({ex.Message})", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                if (response.StatusCode == HttpStatusCode.NotFound && body.Contains("not found", StringComparison.OrdinalIgnoreCase))
                    throw new HttpRequestException($"The model '{call.Model}' is not downloaded yet. Run: ollama pull {call.Model}");
                throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {(body.Length <= 300 ? body : body[..300] + "…")}");
            }

            var result = await response.Content.ReadFromJsonAsync<ChatResponse>(Json, ct);
            var text = CleanAnswer(result?.Message?.Content);
            if (text.Length == 0)
                throw new HttpRequestException(result?.DoneReason == "length"
                    ? "The model ran out of room before answering. Raise Ollama:MaxTokens."
                    : "The model returned an empty answer.");
            return text;
        }
    }

    /// <summary>Removes thinking that some models (Qwen3, DeepSeek) write inline as &lt;think&gt;…&lt;/think&gt;.</summary>
    public static string CleanAnswer(string? text) =>
        ThinkBlock().Replace(text ?? "", "").Trim();

    [GeneratedRegex(@"<think>.*?(</think>|$)", RegexOptions.Singleline)]
    private static partial Regex ThinkBlock();

    private sealed record ChatRequest(string Model, Message[] Messages, bool Stream, bool Think, string KeepAlive, ChatOptions Options);
    private sealed record ChatOptions(int NumPredict);
    private sealed record Message(string Role, string Content);
    private sealed record ChatResponse(Message? Message, string? DoneReason);
}
