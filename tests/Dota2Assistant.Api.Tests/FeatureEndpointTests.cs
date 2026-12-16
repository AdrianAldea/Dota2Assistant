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
}
