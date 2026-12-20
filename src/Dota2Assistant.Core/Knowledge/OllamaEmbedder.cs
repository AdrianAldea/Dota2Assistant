using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dota2Assistant.Core.Knowledge;

/// <summary>Turns text into vectors (embeddings). An interface so tests can use a fake.</summary>
public interface IEmbedder
{
    /// <summary>Name of the embedding model. Vectors from different models can't be compared, so it is saved with them.</summary>
    string Model { get; }

    /// <summary>Embeds notes for the index.</summary>
    Task<float[][]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct);

    /// <summary>Embeds a question to search with.</summary>
    Task<float[]> EmbedQueryAsync(string text, CancellationToken ct);
}

public sealed class KnowledgeOptions
{
    public const string Section = "Knowledge";

    /// <summary>
    /// Local embedding model in Ollama, free like the coach. Download it once with: ollama pull embeddinggemma
    /// (about 600 MB; it barely uses the GPU, so it can stay next to Dota).
    /// </summary>
    public string EmbedModel { get; set; } = "embeddinggemma";

    /// <summary>
    /// EmbeddingGemma was trained with these prefixes: it places a question and the note that answers it closer
    /// together when each says what it is. Set both to "" for a model that doesn't use prefixes (e.g. nomic-embed-text uses
    /// "search_query: " and "search_document: ").
    /// </summary>
    public string QueryPrefix { get; set; } = "task: search result | query: ";
    public string DocumentPrefix { get; set; } = "title: none | text: ";

    /// <summary>Notes embedded per request while indexing.</summary>
    public int BatchSize { get; set; } = 32;

    /// <summary>How many notes are added to a prompt.</summary>
    public int TopK { get; set; } = 4;

    /// <summary>Where the index is saved. Empty = %LOCALAPPDATA%\Dota2Assistant\knowledge.db.</summary>
    public string Path { get; set; } = "";
}

/// <summary>Embeddings from a local Ollama server (POST /api/embed). Free, and nothing leaves your PC.</summary>
public sealed class OllamaEmbedder(HttpClient http, KnowledgeOptions options) : IEmbedder
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Model => options.EmbedModel;

    public async Task<float[][]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var result = new List<float[]>(texts.Count);
        var batch = Math.Max(1, options.BatchSize);
        for (var i = 0; i < texts.Count; i += batch)
            result.AddRange(await EmbedAsync(texts.Skip(i).Take(batch).Select(t => options.DocumentPrefix + t).ToArray(), ct));
        return result.ToArray();
    }

    public async Task<float[]> EmbedQueryAsync(string text, CancellationToken ct) =>
        (await EmbedAsync([options.QueryPrefix + text], ct))[0];

    private async Task<float[][]> EmbedAsync(string[] input, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync("api/embed", new EmbedRequest(options.EmbedModel, input), Json, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException($"Ollama is not reachable at {http.BaseAddress}. Start Ollama and try again. ({ex.Message})", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                if (response.StatusCode == HttpStatusCode.NotFound && body.Contains("not found", StringComparison.OrdinalIgnoreCase))
                    throw new HttpRequestException($"The embedding model '{options.EmbedModel}' is not downloaded yet. Run: ollama pull {options.EmbedModel}");
                throw new HttpRequestException($"Ollama returned {(int)response.StatusCode}: {(body.Length <= 300 ? body : body[..300] + "…")}");
            }

            var result = await response.Content.ReadFromJsonAsync<EmbedResponse>(Json, ct);
            if (result?.Embeddings is not { } vectors || vectors.Length != input.Length || vectors.Any(v => v is null || v.Length == 0))
                throw new HttpRequestException($"Ollama returned no embeddings. Is '{options.EmbedModel}' an embedding model?");
            return vectors;
        }
    }

    private sealed record EmbedRequest(string Model, string[] Input);
    private sealed record EmbedResponse(float[][]? Embeddings);
}
