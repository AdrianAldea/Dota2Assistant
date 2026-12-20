using Dota2Assistant.Core.Stratz;

namespace Dota2Assistant.Core.Knowledge;

/// <summary>
/// Builds the index, the "offline" half of RAG: fetch (STRATZ) → chunk (text notes) → embed (Ollama) → store (SQLite).
/// Run it once, then again after a patch or every week or so; the coach only reads the result.
/// </summary>
public sealed class KnowledgeIndexer(IStratzSource stratz, IEmbedder embedder, KnowledgeStore store, StratzOptions stratzOptions, TimeProvider time)
{
    /// <param name="heroes">Every hero id and its name, from the hero data.</param>
    /// <param name="progress">Short human-readable steps, for the status page.</param>
    /// <returns>How many notes were saved.</returns>
    public async Task<int> RebuildStratzAsync(IReadOnlyDictionary<int, string> heroes, IProgress<string>? progress, CancellationToken ct)
    {
        var bracket = stratzOptions.BracketOrNull;

        // 1. Fetch: one request per few heroes.
        progress?.Report($"Downloading STRATZ stats for {heroes.Count} heroes ({StratzOptions.Describe(bracket)})");
        var stats = await stratz.GetHeroStatsAsync(heroes.Keys.Order().ToList(), bracket, ct,
            new Progress<(int Done, int Total)>(p => progress?.Report($"Downloading STRATZ stats: {p.Done} of {p.Total} heroes")));

        // 2. Chunk: numbers to short notes.
        var chunks = StratzChunker.Chunks(stats, bracket, id => heroes.GetValueOrDefault(id)).ToList();
        if (chunks.Count == 0)
            throw new InvalidOperationException("STRATZ returned no usable stats, so the old index was kept.");

        // 3. Embed: each note's text becomes a vector.
        progress?.Report($"Embedding {chunks.Count} notes with {embedder.Model}");
        var vectors = await embedder.EmbedDocumentsAsync(chunks.Select(c => c.Text).ToList(), ct);

        // 4. Store: replace the old STRATZ notes in one go.
        store.ReplaceSource(StratzChunker.Source, embedder.Model, StratzOptions.Describe(bracket), chunks, vectors, time.GetUtcNow());
        progress?.Report($"Done: {chunks.Count} notes");
        return chunks.Count;
    }
}

/// <summary>The "online" half of RAG: embed the question, find the closest notes, hand their text to the prompt.</summary>
public sealed class KnowledgeRetriever(IEmbedder embedder, KnowledgeStore store, KnowledgeOptions options)
{
    /// <summary>True when there is anything to search, so callers can skip the embedding call otherwise.</summary>
    public bool HasNotes => store.Count > 0;

    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(string question, IReadOnlyCollection<int>? heroIds, CancellationToken ct, int? top = null)
    {
        if (!HasNotes || string.IsNullOrWhiteSpace(question)) return [];
        var vector = await embedder.EmbedQueryAsync(question, ct);
        return store.Search(vector, embedder.Model, top ?? options.TopK, heroIds);
    }
}
