using System.Net;
using System.Text.Json;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Api.Tests;

public class DraftAndItemEndpointTests
{
    [Fact]
    public async Task Pick_suggestions_wait_for_the_hero_data()
    {
        using var app = new TestApp(loadData: false);

        using var response = await app.CreateClient().PostObject("/draft/suggest", new { enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Pick_suggestions_rank_the_counter_first_and_skip_taken_heroes()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().PostObject("/draft/suggest", new { enemies = new[] { "Riki" }, allies = new[] { "Axe" } })).Json();

        var picks = body.GetProperty("picks").EnumerateArray().Select(p => p.GetProperty("hero").GetProperty("localized_name").GetString()).ToList();
        Assert.Equal("Legion Commander", picks[0]);
        Assert.DoesNotContain("Riki", picks);
        Assert.DoesNotContain("Axe", picks);
    }

    [Fact]
    public async Task Unknown_heroes_are_reported_not_fatal()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().PostObject("/draft/suggest", new { enemies = new[] { "Riki", "Nobody" } })).Json();

        Assert.Equal(["Nobody"], body.GetProperty("unknown_heroes").Strings());
    }

    [Fact]
    public async Task Role_filter_keeps_only_that_role()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().PostObject("/draft/suggest", new { enemies = new[] { "Riki" }, role = "Support" })).Json();

        Assert.All(body.GetProperty("picks").EnumerateArray(), p => Assert.Equal("Lion", p.GetProperty("hero").GetProperty("localized_name").GetString()));
    }

    [Fact]
    public async Task Saved_draft_round_trips_and_is_capped()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        using var put = await http.PutAsync("/draft/current", new StringContent(
            JsonSerializer.Serialize(new { enemies = new[] { "1", "2", "3", "4", "5", "6" }, allies = new[] { "Axe" } }),
            System.Text.Encoding.UTF8, "application/json"));
        var draft = await (await http.GetAsync("/draft/current")).Json();

        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        Assert.Equal(5, draft.GetProperty("enemies").GetArrayLength());
        Assert.Equal(["Axe"], draft.GetProperty("allies").Strings());
    }

    [Fact]
    public async Task Item_suggestions_need_a_hero()
    {
        using var app = new TestApp();

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/items/suggest")).StatusCode);
    }

    [Fact]
    public async Task Item_suggestions_for_an_unknown_hero_are_not_found()
    {
        using var app = new TestApp();

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/items/suggest?hero=nobody")).StatusCode);
    }

    [Fact]
    public async Task Item_suggestions_from_the_url_answer_the_enemies()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/items/suggest?hero=axe&gold=5000&time=900&enemies=Riki")).Json();
        var keys = body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToList();

        Assert.Equal("Mid", body.GetProperty("stage").GetString());
        Assert.Contains("dust", keys);
    }

    [Fact]
    public async Task Item_suggestions_use_the_live_game_and_skip_what_you_own()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi(clock: 300, items: """{"slot0":{"name":"item_blink"}}"""));

        var body = await (await http.GetAsync("/items/suggest")).Json();
        var keys = body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToList();

        Assert.Equal("Legion Commander", body.GetProperty("hero").GetString());
        Assert.Equal(4200, body.GetProperty("gold").GetInt32());
        Assert.DoesNotContain("blink", keys);
    }

    [Fact]
    public async Task Enemy_items_seen_on_screen_add_threats_to_the_live_suggestions()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi(matchId: "5"));
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = [TestData.Lion.ToString()] });
        app.Get<EnemyItemLog>().Record("5", new EnemyItemReading(TestData.Lion, ["blink"]), 800);

        var body = await (await http.GetAsync("/items/suggest")).Json();
        var lion = body.GetProperty("enemy_threats").EnumerateArray().Single(t => t.GetProperty("enemy").GetString() == "Lion");

        Assert.Contains(lion.GetProperty("threats").Strings(), t => t.Contains("Blink Dagger"));
    }
}
