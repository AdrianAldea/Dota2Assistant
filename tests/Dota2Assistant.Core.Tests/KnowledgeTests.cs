using System.Net;
using System.Text;
using System.Text.Json;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Knowledge;
using Dota2Assistant.Core.Stratz;

namespace Dota2Assistant.Core.Tests;

public sealed class KnowledgeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"d2a-knowledge-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private KnowledgeStore Store() => new(Path.Combine(_folder, "knowledge.db"));

    // ---- Vector math ----

    [Fact]
    public void Cosine_is_1_for_the_same_direction_and_0_for_unrelated()
    {
        Assert.Equal(1, VectorMath.Cosine([1, 2, 3], [2, 4, 6]), 6);
        Assert.Equal(0, VectorMath.Cosine([1, 0], [0, 5]), 6);
        Assert.Equal(-1, VectorMath.Cosine([1, 0], [-3, 0]), 6);
    }

    [Fact]
    public void Normalized_vectors_have_length_1_and_survive_the_trip_through_bytes()
    {
        var v = VectorMath.Normalize([3, 4]);
        Assert.Equal([0.6f, 0.8f], v);
        Assert.Equal(v, VectorMath.FromBytes(VectorMath.ToBytes(v)));
        Assert.Equal([0f, 0f], VectorMath.Normalize([0, 0]));
    }

    // ---- The store ----

    private static KnowledgeChunk Note(string id, int? hero, string text) => new(id, "stratz", hero, id, text);

    [Fact]
    public void Finds_the_closest_notes_first()
    {
        var store = Store();
        store.ReplaceSource("stratz", "m", "all", [Note("a", 1, "a"), Note("b", 2, "b"), Note("c", 3, "c")],
            [[1, 0, 0], [0.7f, 0.7f, 0], [0, 0, 1]], DateTimeOffset.UnixEpoch);

        var hits = store.Search([1, 0.1f, 0], "m", top: 2);

        Assert.Equal(["a", "b"], hits.Select(h => h.Chunk.Id));
        Assert.True(hits[0].Score > hits[1].Score);
    }

    [Fact]
    public void The_hero_filter_keeps_only_notes_about_those_heroes()
    {
        var store = Store();
        store.ReplaceSource("stratz", "m", "all", [Note("a", 1, "a"), Note("b", 2, "b"), Note("none", null, "c")],
            [[1, 0], [0, 1], [1, 0]], DateTimeOffset.UnixEpoch);

        var hits = store.Search([1, 0], "m", top: 5, heroIds: [2]);

        Assert.Equal(["b"], hits.Select(h => h.Chunk.Id));
    }

    [Fact]
    public void Vectors_from_another_model_are_not_compared()
    {
        var store = Store();
        store.ReplaceSource("stratz", "old-model", "all", [Note("a", 1, "a")], [[1, 0]], DateTimeOffset.UnixEpoch);
        Assert.Empty(store.Search([1, 0], "new-model", top: 5));
    }

    [Fact]
    public void A_rebuild_replaces_the_source_and_is_saved_to_disk()
    {
        var store = Store();
        store.ReplaceSource("stratz", "m", "all", [Note("a", 1, "old"), Note("b", 2, "old")], [[1, 0], [0, 1]], DateTimeOffset.UnixEpoch);
        var built = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        store.ReplaceSource("stratz", "m", "Legend–Ancient", [Note("a", 1, "new")], [[1, 0]], built);

        // A second store on the same file sees the same thing: it's on disk, not only in memory.
        var reopened = Store();
        Assert.Equal(1, reopened.Count);
        Assert.Equal("new", reopened.Search([1, 0], "m", 5)[0].Chunk.Text);
        var info = Assert.Single(reopened.Sources());
        Assert.Equal(new KnowledgeSourceInfo("stratz", "m", "Legend–Ancient", 1, built), info);
    }

    // ---- The Ollama embedder ----

    private sealed class FakeHandler(HttpStatusCode status, Func<int, string> answer) : HttpMessageHandler
    {
        public List<JsonElement> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
            Bodies.Add(body);
            Assert.Equal("http://localhost:11434/api/embed", request.RequestUri!.ToString());
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(answer(body.GetProperty("input").GetArrayLength()), Encoding.UTF8, "application/json"),
            };
        }
    }

    private static string Vectors(int count) =>
        JsonSerializer.Serialize(new { embeddings = Enumerable.Range(0, count).Select(i => new[] { i, 1f }) });

    private static OllamaEmbedder Embedder(FakeHandler handler, int batch = 32) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:11434/") }, new KnowledgeOptions { BatchSize = batch });

    [Fact]
    public async Task Embeds_notes_in_batches_with_the_document_prefix()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, Vectors);

        var vectors = await Embedder(handler, batch: 2).EmbedDocumentsAsync(["one", "two", "three"], CancellationToken.None);

        Assert.Equal(3, vectors.Length);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal("embeddinggemma", handler.Bodies[0].GetProperty("model").GetString());
        Assert.Equal("title: none | text: one", handler.Bodies[0].GetProperty("input")[0].GetString());
        Assert.Equal("title: none | text: three", handler.Bodies[1].GetProperty("input")[0].GetString());
    }

    [Fact]
    public async Task Embeds_a_question_with_the_query_prefix()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, Vectors);
        var vector = await Embedder(handler).EmbedQueryAsync("who counters axe", CancellationToken.None);
        Assert.Equal([0f, 1f], vector);
        Assert.Equal("task: search result | query: who counters axe", handler.Bodies[0].GetProperty("input")[0].GetString());
    }

    [Fact]
    public async Task Says_how_to_download_a_missing_model()
    {
        var handler = new FakeHandler(HttpStatusCode.NotFound, _ => """{"error":"model \"embeddinggemma\" not found, try pulling it first"}""");
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Embedder(handler).EmbedQueryAsync("x", CancellationToken.None));
        Assert.Contains("ollama pull embeddinggemma", ex.Message);
    }

    // ---- The whole pipeline: fetch, chunk, embed, store, search ----

    private sealed class FakeStratz(params StratzHeroStats[] stats) : IStratzSource
    {
        public string? Bracket { get; private set; }

        public Task<IReadOnlyList<StratzHeroStats>> GetHeroStatsAsync(IReadOnlyList<int> heroIds, string? bracket,
            CancellationToken ct, IProgress<(int Done, int Total)>? progress = null)
        {
            Bracket = bracket;
            return Task.FromResult<IReadOnlyList<StratzHeroStats>>(stats.Where(s => heroIds.Contains(s.HeroId)).ToList());
        }
    }

    /// <summary>Vectors from word counts, so notes that share words with the question score higher.</summary>
    private sealed class WordEmbedder : IEmbedder
    {
        private static readonly string[] Words = ["axe", "bane", "lane", "against"];
        public string Model => "words";
        public Task<float[][]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct) => Task.FromResult(texts.Select(V).ToArray());
        public Task<float[]> EmbedQueryAsync(string text, CancellationToken ct) => Task.FromResult(V(text));
        private static float[] V(string t) => [.. Words.Select(w => (float)(t.ToLowerInvariant().Split(w).Length - 1)), 0.1f];
    }

    [Fact]
    public async Task Builds_the_index_from_STRATZ_and_finds_the_lane_note_for_a_lane_question()
    {
        var stratz = new FakeStratz(
            new StratzHeroStats(2, [new(3, 500, 300)], [new(3, 200, 120, 30, 50)]),
            new StratzHeroStats(3, [new(2, 500, 200)], [new(2, 200, 50, 30, 120)]));
        var store = Store();
        var embedder = new WordEmbedder();
        var indexer = new KnowledgeIndexer(stratz, embedder, store, new StratzOptions { Bracket = "CRUSADER_ARCHON" }, TimeProvider.System);

        var count = await indexer.RebuildStratzAsync(new Dictionary<int, string> { [2] = "Axe", [3] = "Bane" }, null, CancellationToken.None);

        Assert.Equal(4, count);
        Assert.Equal("CRUSADER_ARCHON", stratz.Bracket);
        Assert.Equal("Crusader–Archon", Assert.Single(store.Sources()).Detail);

        var hits = await new KnowledgeRetriever(embedder, store, new KnowledgeOptions()).SearchAsync("Axe lane", [2], CancellationToken.None, top: 1);
        Assert.Equal("stratz:CRUSADER_ARCHON:2:lane", Assert.Single(hits).Chunk.Id);
    }

    [Fact]
    public async Task An_empty_answer_keeps_the_old_index()
    {
        var store = Store();
        store.ReplaceSource("stratz", "words", "all", [Note("old", 2, "old")], [[1, 0, 0, 0, 0]], DateTimeOffset.UnixEpoch);
        var indexer = new KnowledgeIndexer(new FakeStratz(), new WordEmbedder(), store, new StratzOptions(), TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            indexer.RebuildStratzAsync(new Dictionary<int, string> { [2] = "Axe" }, null, CancellationToken.None));
        Assert.Equal(1, store.Count);
    }

    // ---- Prompts ----

    [Fact]
    public void Notes_are_added_to_the_prompt_only_when_there_are_some()
    {
        var without = CoachPrompts.ForQuestion("what now?", ["Fact."]);
        Assert.Equal(without, CoachPrompts.ForQuestion("what now?", ["Fact."], []));
        Assert.DoesNotContain("STRATZ", without);

        var with = CoachPrompts.ForQuestion("what now?", ["Fact."], ["Axe wins 55% against Bane."]);
        Assert.Contains("statistics from STRATZ", with);
        Assert.Contains("- Axe wins 55% against Bane.", with);
        Assert.EndsWith("My question: what now?", with);
    }
}
