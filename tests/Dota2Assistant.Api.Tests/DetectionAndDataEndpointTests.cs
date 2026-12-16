using System.Net;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;

namespace Dota2Assistant.Api.Tests;

public class DetectionAndDataEndpointTests
{
    [Fact]
    public async Task Item_targets_are_empty_outside_a_match()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/detect/items/targets")).Json();

        Assert.False(body.GetProperty("in_game").GetBoolean());
    }

    [Fact]
    public async Task Item_targets_list_the_enemies_abilities_from_the_hero_data()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi());
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = ["Lion"] });

        var body = await (await http.GetAsync("/detect/items/targets")).Json();

        Assert.True(body.GetProperty("in_game").GetBoolean());
        var lion = Assert.Single(body.GetProperty("enemies").EnumerateArray());
        Assert.Equal(["lion_impale", "lion_finger_of_death"], lion.GetProperty("abilities").Strings());
        Assert.Contains("black_king_bar", body.GetProperty("items").Strings());
    }

    [Fact]
    public async Task Items_of_a_hero_not_in_the_draft_are_refused()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi());
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = ["Lion"] });

        using var response = await http.PostObject("/detect/items", new { hero_id = TestData.Axe, items = new[] { "blink" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Enemy_items_are_recorded_once_with_the_game_clock()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi(clock: 840));
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = [TestData.Lion.ToString()] });

        var first = await (await http.PostObject("/detect/items", new { hero_id = TestData.Lion, items = new[] { "blink", "made_up_item" } })).Json();
        var again = await (await http.PostObject("/detect/items", new { hero_id = TestData.Lion, items = new[] { "item_blink" } })).Json();
        var seen = await (await http.GetAsync("/detect/items")).Json();

        Assert.Equal(1, first.GetProperty("added").GetInt32());
        Assert.Equal(0, again.GetProperty("added").GetInt32());
        var item = Assert.Single(seen.EnumerateArray());
        Assert.Equal("Blink Dagger", item.GetProperty("item").GetString());
        Assert.Equal("14:00", item.GetProperty("first_seen").GetString());
    }

    [Fact]
    public async Task Screen_reading_fills_the_enemies_from_the_other_side()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi(team: "radiant"));

        await http.PostObject("/detect/screen", new
        {
            left = new[] { TestData.Legion, TestData.Axe },
            right = new[] { TestData.Riki, TestData.Lion },
            layout = "Match",
        });

        var draft = app.Get<CurrentDraft>().State;
        Assert.Equal([TestData.Riki.ToString(), TestData.Lion.ToString()], draft.Enemies);
        Assert.Equal([TestData.Axe.ToString()], draft.Allies);
        Assert.Equal("detected", draft.Source);
    }

    [Fact]
    public async Task Detection_status_is_off_by_default()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/detect/status")).Json();

        Assert.False(body.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Heroes_are_listed_and_found_by_any_name()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        var all = await (await http.GetAsync("/heroes")).Json();
        var byName = await (await http.GetAsync("/heroes/legion_commander")).Json();

        Assert.Equal(5, all.GetArrayLength());
        Assert.Equal(TestData.Legion, byName.GetProperty("id").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/heroes/nobody")).StatusCode);
    }

    [Fact]
    public async Task Profile_reports_the_pool_state()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/profile")).Json();

        Assert.True(body.GetProperty("enabled").GetBoolean());
        // No pool fetched yet: null values are left out of the JSON.
        Assert.False(body.TryGetProperty("profile", out _));
    }

    [Fact]
    public async Task Pages_are_served()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        var index = await http.GetAsync("/");
        var overlay = await http.GetAsync("/overlay.html");

        Assert.Equal(HttpStatusCode.OK, index.StatusCode);
        Assert.Equal(HttpStatusCode.OK, overlay.StatusCode);
        Assert.Equal("no-cache", index.Headers.CacheControl?.ToString());
    }
}
