using System.Net;
using System.Net.Http.Json;
using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Api.Tests;

/// <summary>The Settings tab's on/off switches: listed, changed, and obeyed by each feature's endpoints.</summary>
public class FeatureEndpointTests
{
    [Fact]
    public async Task Every_feature_is_listed_and_on_by_default()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/features")).Json();

        Assert.Equal(FeatureSwitches.All.Count, body.GetArrayLength());
        Assert.All(body.EnumerateArray(), f => Assert.True(f.GetProperty("on").GetBoolean()));
    }

    [Fact]
    public async Task A_switch_is_changed_and_saved()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        using var put = await http.PutAsJsonAsync("/features/picks", new { on = false });
        var list = await (await http.GetAsync("/features")).Json();

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.False(list.EnumerateArray().Single(f => f.GetProperty("key").GetString() == "picks").GetProperty("on").GetBoolean());
        // Kept after a restart.
        Assert.False(new FeatureSwitches(Path.Combine(app.Folder, "features.json")).IsOn(Feature.Picks));
    }

    [Fact]
    public async Task Unknown_feature_is_404()
    {
        using var app = new TestApp();

        using var put = await app.CreateClient().PutAsJsonAsync("/features/nothing", new { on = false });

        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
    }

    [Theory]
    [InlineData(Feature.Picks, "POST", "/draft/suggest", """{"enemies":["Riki"]}""")]
    [InlineData(Feature.Items, "GET", "/items/suggest?hero=axe", null)]
    [InlineData(Feature.CoachExplain, "POST", "/coach/draft", """{"enemies":["Riki"]}""")]
    [InlineData(Feature.Why, "POST", "/coach/why/pick", """{"hero":"Axe","enemies":["Riki"]}""")]
    [InlineData(Feature.GamePlan, "POST", "/coach/plan", """{"hero":"Axe","enemies":["Riki"]}""")]
    [InlineData(Feature.SmartItems, "GET", "/coach/items/smart", null)]
    [InlineData(Feature.Ask, "POST", "/coach/ask", """{"question":"What now?"}""")]
    [InlineData(Feature.Reviews, "POST", "/coach/review", """{"match_id":1}""")]
    [InlineData(Feature.HeroPool, "POST", "/profile/refresh", """{"steam_id":"1"}""")]
    [InlineData(Feature.ScreenHeroes, "POST", "/detect/screen", """{"left":[],"right":[]}""")]
    [InlineData(Feature.ScreenItems, "POST", "/detect/items", """{"hero_id":1,"items":[]}""")]
    public async Task A_feature_that_is_off_answers_403_and_the_coach_is_not_asked(string feature, string method, string url, string? json)
    {
        using var app = new TestApp();
        app.Get<FeatureSwitches>().Set(feature, false);
        var http = app.CreateClient();

        using var response = method == "GET" ? await http.GetAsync(url) : await http.PostJson(url, json!);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("turned off", (await response.Json()).GetProperty("detail").GetString());
        Assert.Empty(app.Coach.Calls);
    }

    [Fact]
    public async Task Item_reader_gets_nothing_to_look_for_while_off()
    {
        using var app = new TestApp();
        app.Get<FeatureSwitches>().Set(Feature.ScreenItems, false);

        var body = await (await app.CreateClient().GetAsync("/detect/items/targets")).Json();

        Assert.False(body.GetProperty("in_game").GetBoolean());
    }

    [Fact]
    public async Task Tips_and_profile_report_their_switch()
    {
        using var app = new TestApp();
        var switches = app.Get<FeatureSwitches>();
        switches.Set(Feature.LiveTips, false);
        switches.Set(Feature.HeroPool, false);
        var http = app.CreateClient();

        Assert.False((await (await http.GetAsync("/coach/tips")).Json()).GetProperty("enabled").GetBoolean());
        Assert.False((await (await http.GetAsync("/profile")).Json()).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Switching_back_on_works_again()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        (await http.PutAsJsonAsync("/features/picks", new { on = false })).Dispose();
        using var off = await http.PostObject("/draft/suggest", new { enemies = new[] { "Riki" } });
        (await http.PutAsJsonAsync("/features/picks", new { on = true })).Dispose();
        using var on = await http.PostObject("/draft/suggest", new { enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.Forbidden, off.StatusCode);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
    }

    [Fact]
    public async Task One_feature_off_leaves_the_others_working()
    {
        using var app = new TestApp();
        app.Get<FeatureSwitches>().Set(Feature.CoachExplain, false);
        var http = app.CreateClient();

        using var picks = await http.PostObject("/draft/suggest", new { enemies = new[] { "Riki" } });
        using var why = await http.PostObject("/coach/why/pick", new { hero = "Legion Commander", enemies = new[] { "Riki" } });
        using var explain = await http.PostObject("/coach/draft", new { enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.OK, picks.StatusCode);
        Assert.Equal(HttpStatusCode.OK, why.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, explain.StatusCode);
    }

    [Fact]
    public async Task Coach_read_of_the_hero_pool_needs_both_switches()
    {
        using var app = new TestApp();
        var switches = app.Get<FeatureSwitches>();
        var http = app.CreateClient();

        switches.Set(Feature.HeroPool, false);
        using var poolOff = await http.PostAsync("/coach/profile", null);
        switches.Set(Feature.HeroPool, true);
        switches.Set(Feature.CoachExplain, false);
        using var coachOff = await http.PostAsync("/coach/profile", null);

        Assert.Equal(HttpStatusCode.Forbidden, poolOff.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, coachOff.StatusCode);
    }

    [Fact]
    public async Task Hero_pool_switch_removes_the_pool_bonus_from_the_pick_list()
    {
        using var app = new TestApp();
        await app.Get<Dota2Assistant.Core.Draft.HeroPool>().SetAsync(Dota2Assistant.Core.Draft.HeroPool.Build(1,
            [new() { HeroId = TestData.Clinkz, Games = 80, Win = 50, LastPlayed = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }],
            id => app.Get<Dota2Assistant.Core.Data.DotaDataRepository>().GetHero(id), DateTimeOffset.UtcNow, 180), default);
        var http = app.CreateClient();

        async Task<bool> ClinkzIsComfort()
        {
            var body = await (await http.PostObject("/draft/suggest", new { enemies = new[] { "Riki" }, top = 50 })).Json();
            return body.GetProperty("picks").EnumerateArray()
                .Single(p => p.GetProperty("hero").GetProperty("id").GetInt32() == TestData.Clinkz).GetProperty("is_comfort").GetBoolean();
        }

        Assert.True(await ClinkzIsComfort());
        app.Get<FeatureSwitches>().Set(Feature.HeroPool, false);
        Assert.False(await ClinkzIsComfort());
    }

    // The pages hide a feature that is off with CSS rules on body.off-<key>, and read the switches from /features.
    // A new feature added to FeatureSwitches.All without a rule would stay visible on the page while off.
    [Fact]
    public async Task Draft_page_has_a_hide_rule_for_every_switch()
    {
        using var app = new TestApp();
        var page = await app.CreateClient().GetStringAsync("/");

        Assert.Contains("fetch(\"/features\")", page);
        // The two screen readers are in the overlay app, not on this page (see the overlay's tray menu).
        // Recording coach questions has nothing to show or hide: it only saves files in the background.
        var onThisPage = FeatureSwitches.All.Where(f => f.Key is not (Feature.ScreenHeroes or Feature.ScreenItems or Feature.RecordPrompts));
        Assert.All(onThisPage, f => Assert.Contains($"body.off-{f.Key} ", page));
    }

    [Theory]
    [InlineData(Feature.Picks)]
    [InlineData(Feature.Items)]
    [InlineData(Feature.GamePlan)]
    [InlineData(Feature.LiveTips)]
    [InlineData(Feature.SmartItems)]
    [InlineData(Feature.Ask)]
    public async Task Overlay_page_checks_the_switches_it_shows(string key)
    {
        using var app = new TestApp();
        var page = await app.CreateClient().GetStringAsync("/overlay.html");

        Assert.Contains("json(\"/features\")", page);
        Assert.Contains($"on(\"{key}\")", page);
    }
}
