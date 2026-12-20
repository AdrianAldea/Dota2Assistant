using System.Net;
using Dota2Assistant.Api.Knowledge;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Knowledge;

namespace Dota2Assistant.Api.Tests;

/// <summary>The knowledge index (RAG) from the outside: status, search, rebuild, and what the coach prompts get.</summary>
public class KnowledgeEndpointTests
{
    /// <summary>Two notes, as a rebuild from STRATZ would save them, embedded with the fake model.</summary>
    private static void AddNotes(TestApp app)
    {
        KnowledgeChunk[] notes =
        [
            new("stratz:ALL:2:lane", "stratz", TestData.Axe, "Axe laning", "Axe lane: Axe wins the lane most often against Riki."),
            new("stratz:ALL:26:vs", "stratz", TestData.Lion, "Lion matchups", "Lion counters: Lion is weakest against Legion."),
        ];
        app.Get<KnowledgeStore>().ReplaceSource("stratz", app.Embedder.Model, "all brackets", notes,
            notes.Select(n => FakeEmbedder.Vector(n.Text)).ToList(), DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Status_says_what_is_missing()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/knowledge/status")).Json();

        Assert.True(body.GetProperty("on").GetBoolean());
        Assert.Equal(0, body.GetProperty("notes").GetInt32());
        Assert.True(body.GetProperty("needs_rebuild").GetBoolean());
        Assert.Equal("fake-embed", body.GetProperty("embed_model").GetString());
    }

    [Fact]
    public async Task Search_finds_the_closest_note_and_can_be_limited_to_heroes()
    {
        using var app = new TestApp();
        AddNotes(app);
        var http = app.CreateClient();

        var any = await (await http.GetAsync("/knowledge/search?q=who+counters+lion")).Json();
        Assert.Equal("Lion matchups", any.GetProperty("hits")[0].GetProperty("title").GetString());

        var axeOnly = await (await http.GetAsync("/knowledge/search?q=who+counters+lion&heroes=axe")).Json();
        Assert.Equal(["Axe laning"], axeOnly.GetProperty("hits").EnumerateArray().Select(h => h.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task Search_on_an_empty_index_explains_how_to_fill_it()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().GetAsync("/knowledge/search?q=axe");
        var body = await response.Json();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("rebuild", body.GetProperty("message").GetString());
        Assert.Equal(0, body.GetProperty("hits").GetArrayLength());
    }

    [Fact]
    public async Task Rebuild_needs_a_STRATZ_token()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostJson("/knowledge/rebuild", "{}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("stratz.com/api", (await response.Json()).GetProperty("message").GetString());
    }

    [Fact]
    public async Task The_game_plan_gets_the_notes_about_the_draft()
    {
        using var app = new TestApp();
        AddNotes(app);

        using var response = await app.CreateClient().PostObject("/coach/plan", new { hero = "Axe", enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("statistics from STRATZ", app.Coach.LastPrompt);
        Assert.Contains("Axe wins the lane most often against Riki", app.Coach.LastPrompt);
        // Lion is not in this draft, so his note is not even searched.
        Assert.DoesNotContain("Lion counters", app.Coach.LastPrompt);
        Assert.Contains("Axe against Riki", Assert.Single(app.Embedder.Queries));
    }

    [Fact]
    public async Task Why_and_questions_get_notes_too()
    {
        using var app = new TestApp();
        AddNotes(app);
        var http = app.CreateClient();

        (await http.PostObject("/coach/why/pick", new { hero = "Legion Commander", enemies = new[] { "Lion" } })).EnsureSuccessStatusCode();
        Assert.Contains("Lion is weakest against Legion", app.Coach.LastPrompt);

        await http.Gsi(TestData.Gsi(hero: "npc_dota_hero_axe"));
        (await http.PostObject("/coach/ask", new { question = "How do I lane against Riki?" })).EnsureSuccessStatusCode();
        Assert.Contains("Axe wins the lane most often against Riki", app.Coach.LastPrompt);
    }

    [Fact]
    public async Task The_coach_still_answers_when_the_search_fails_or_the_feature_is_off()
    {
        using var app = new TestApp();
        AddNotes(app);
        var http = app.CreateClient();

        app.Embedder.Error = new HttpRequestException("Ollama is not reachable");
        (await http.PostObject("/coach/plan", new { hero = "Axe", enemies = new[] { "Riki" } })).EnsureSuccessStatusCode();
        Assert.DoesNotContain("STRATZ", app.Coach.LastPrompt);

        app.Embedder.Error = null;
        app.Get<FeatureSwitches>().Set(Feature.Knowledge, false);
        (await http.PostObject("/coach/plan", new { hero = "Axe", enemies = new[] { "Lion" } })).EnsureSuccessStatusCode();
        Assert.DoesNotContain("STRATZ", app.Coach.LastPrompt);
        Assert.Single(app.Embedder.Queries); // only the failed one: with the feature off nothing is searched
    }

    [Fact]
    public void A_week_old_index_or_a_new_embedding_model_needs_a_rebuild()
    {
        using var app = new TestApp();
        AddNotes(app);
        var knowledge = app.Get<KnowledgeService>();
        Assert.False(knowledge.NeedsRebuild);

        app.Get<KnowledgeStore>().ReplaceSource("stratz", app.Embedder.Model, "all brackets", [], [],
            DateTimeOffset.UtcNow - KnowledgeService.RebuildAfter - TimeSpan.FromHours(1));
        Assert.True(knowledge.NeedsRebuild);

        app.Get<KnowledgeStore>().ReplaceSource("stratz", "another-model", "all brackets", [], [], DateTimeOffset.UtcNow);
        Assert.True(knowledge.NeedsRebuild);
    }
}
