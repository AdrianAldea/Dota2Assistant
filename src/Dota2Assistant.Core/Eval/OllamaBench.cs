using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dota2Assistant.Core.Coach;

namespace Dota2Assistant.Core.Eval;

/// <summary>One model's answer to one case, with the timings Ollama reports.</summary>
public sealed record BenchRun
{
    public required EvalCase Case { get; init; }
    public required string Model { get; init; }
    public bool Think { get; init; }

    /// <summary>The answer, with any &lt;think&gt; text removed. Empty when <see cref="Error"/> is set.</summary>
    public string Answer { get; init; } = "";

    /// <summary>Why the model gave no answer (not downloaded, timed out...). Null when it answered.</summary>
    public string? Error { get; init; }

    /// <summary>Wall-clock time from asking to the full answer, as the player would wait for it.</summary>
    public double Seconds { get; init; }

    /// <summary>Time Ollama spent loading the model into memory. High on the first case of each model.</summary>
    public double LoadSeconds { get; init; }

    /// <summary>Answer tokens per second (eval_count / eval_duration). The number to compare for speed.</summary>
    public double TokensPerSecond { get; init; }

    public int AnswerTokens { get; init; }
    public int PromptTokens { get; init; }

    /// <summary>Share of the model in video memory, 0 to 1, from /api/ps. Below 1 = partly on the CPU, much slower.</summary>
    public double? GpuShare { get; init; }

    /// <summary>Scores by evaluator name, 0 to 1. Filled in by <see cref="EvalRunner"/>.</summary>
    public Dictionary<string, EvalScore> Scores { get; init; } = [];
}

/// <summary>
/// Asks a local Ollama server one case on one model and measures it. Separate from <see cref="OllamaClient"/>
/// because the app's client throws the timings away, and here they are the point.
/// </summary>
public sealed class OllamaBench(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Asks <paramref name="model"/> the case's exact system prompt and prompt, with the case's answer length.</summary>
    /// <param name="think">Let the model reason first. Slower; worth testing for the game plan, review and hero pool.</param>
    /// <param name="keepAlive">How long Ollama keeps the model loaded afterwards. "0" unloads it at once.</param>
    public async Task<BenchRun> RunAsync(EvalCase c, string model, bool think, string keepAlive, CancellationToken ct)
    {
        var request = new ChatRequest(model,
            [new Message("system", c.System), new Message("user", c.Prompt)],
            Stream: false, Think: think, KeepAlive: keepAlive,
            // Thinking uses answer tokens too, so give it room or the visible answer comes back empty.
            new ChatOptions(think ? Math.Max(c.MaxTokens, 400) * 4 : Math.Max(c.MaxTokens, 100)));

        var watch = Stopwatch.StartNew();
        try
        {
            // A plain string body (with a length), like OllamaClient, rather than a streamed JSON body.
            using var content = new StringContent(JsonSerializer.Serialize(request, Json), System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync("api/chat", content, ct);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                var hint = body.Contains("not found", StringComparison.OrdinalIgnoreCase) ? $" Run: ollama pull {model}" : "";
                return Failed(c, model, think, watch, $"Ollama returned {(int)response.StatusCode}: {Short(body)}{hint}");
            }

            var result = await response.Content.ReadFromJsonAsync<ChatResponse>(Json, ct);
            var seconds = watch.Elapsed.TotalSeconds;
            var answer = OllamaClient.CleanAnswer(result?.Message?.Content);
            return new BenchRun
            {
                Case = c,
                Model = model,
                Think = think,
                Answer = answer,
                Error = answer.Length == 0 ? "Empty answer (ran out of tokens?)" : null,
                Seconds = Math.Round(seconds, 2),
                LoadSeconds = Math.Round(Ns(result?.LoadDuration), 2),
                AnswerTokens = result?.EvalCount ?? 0,
                PromptTokens = result?.PromptEvalCount ?? 0,
                TokensPerSecond = result?.EvalDuration is > 0 ? Math.Round(result.EvalCount / Ns(result.EvalDuration), 1) : 0,
                GpuShare = await GpuShareAsync(model, ct),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return Failed(c, model, think, watch, $"Ollama not reachable or too slow: {ex.Message}");
        }
    }

    /// <summary>
    /// How much of the model sits in video memory right now (size_vram / size from GET /api/ps), or null if unknown.
    /// Checked right after each answer, while the model is still loaded.
    /// </summary>
    public async Task<double?> GpuShareAsync(string model, CancellationToken ct)
    {
        try
        {
            var ps = await http.GetFromJsonAsync<PsResponse>("api/ps", Json, ct);
            var loaded = ps?.Models?.FirstOrDefault(m => m.Name == model || m.Model == model);
            return loaded is { Size: > 0 } ? Math.Round((double)loaded.SizeVram / loaded.Size, 2) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static BenchRun Failed(EvalCase c, string model, bool think, Stopwatch watch, string error) => new()
    {
        Case = c, Model = model, Think = think, Error = error, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 2),
    };

    // Ollama reports durations in nanoseconds.
    private static double Ns(long? nanoseconds) => (nanoseconds ?? 0) / 1e9;

    private static string Short(string text) => text.Length <= 200 ? text : text[..200] + "…";

    private sealed record ChatRequest(string Model, Message[] Messages, bool Stream, bool Think, string KeepAlive, ChatOptions Options);
    private sealed record ChatOptions(int NumPredict);
    private sealed record Message(string Role, string Content);
    private sealed record ChatResponse(Message? Message, long? LoadDuration, int PromptEvalCount, int EvalCount, long? EvalDuration);
    private sealed record PsResponse(List<PsModel>? Models);
    private sealed record PsModel(string? Name, string? Model, long Size, long SizeVram);
}
