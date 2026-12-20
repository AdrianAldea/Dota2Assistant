using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Dota2Assistant.Api.Coach;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.State;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Dota2Assistant.Api.Tests;

/// <summary>
/// The switches while things are going on: each feature off on its own, changed in the middle of a match, and what the
/// background services do when a switch goes off and on again.
/// </summary>
public class FeatureLogicTests
{
    // ---- One feature at a time ----

    private static readonly (string Feature, string Method, string Url, string? Body)[] Calls =
    [
        (Feature.Picks, "POST", "/draft/suggest", """{"enemies":["Riki"]}"""),
        (Feature.Items, "GET", "/items/suggest", null),
        (Feature.HeroPool, "POST", "/profile/refresh", "{}"),
        (Feature.CoachExplain, "POST", "/coach/draft", """{"enemies":["Riki"]}"""),
        (Feature.CoachExplain, "GET", "/coach/items", null),
        (Feature.Why, "POST", "/coach/why/pick", """{"hero":"Legion Commander","enemies":["Riki"]}"""),
        (Feature.Why, "POST", "/coach/why/item", """{"item":"black_king_bar","enemies":["Lion"]}"""),
        (Feature.GamePlan, "POST", "/coach/plan", """{"hero":"Axe","enemies":["Riki"]}"""),
        (Feature.SmartItems, "GET", "/coach/items/smart", null),
        (Feature.Ask, "POST", "/coach/ask", """{"question":"What now?"}"""),
        (Feature.Reviews, "POST", "/coach/review", "{}"),
        (Feature.ScreenHeroes, "POST", "/detect/screen", """{"left":[],"right":[]}"""),
        (Feature.ScreenItems, "POST", "/detect/items", """{"hero_id":32,"items":[]}"""),
        (Feature.Knowledge, "GET", "/knowledge/search?q=axe", null),
    ];

    public static TheoryData<string> Features => [.. FeatureSwitches.All.Select(f => f.Key)];

    private static async Task<HttpStatusCode> Send(HttpClient http, string method, string url, string? body)
    {
        using var response = method == "GET" ? await http.GetAsync(url) : await http.PostJson(url, body!);
        return response.StatusCode;
    }

    /// <summary>A match with no match id and no Steam id, so the review and the hero pool stop before calling OpenDota.</summary>
    private static string OfflineMatch => TestData.Gsi(matchId: "0", steamId: "");

    [Theory]
    [MemberData(nameof(Features))]
    public async Task Turning_one_off_leaves_every_other_feature_working(string feature)
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(OfflineMatch);

        using var put = await http.PutAsJsonAsync($"/features/{feature}", new { on = false });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        foreach (var c in Calls)
        {
            var status = await Send(http, c.Method, c.Url, c.Body);
            Assert.True((status == HttpStatusCode.Forbidden) == (c.Feature == feature), $"{feature} off: {c.Url} answered {(int)status}");
        }
    }

    [Theory]
    [MemberData(nameof(Features))]
    public async Task One_feature_works_with_all_the_others_off(string feature)
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(OfflineMatch);
        foreach (var f in FeatureSwitches.All)
            app.Get<FeatureSwitches>().Set(f.Key, f.Key == feature);

        foreach (var c in Calls)
        {
            var status = await Send(http, c.Method, c.Url, c.Body);
            Assert.True((status == HttpStatusCode.Forbidden) == (c.Feature != feature), $"only {feature} on: {c.Url} answered {(int)status}");
        }
    }

    [Fact]
    public async Task Saved_reviews_can_still_be_read_while_reviews_are_off()
    {
        using var app = new TestApp();
        app.Get<FeatureSwitches>().Set(Feature.Reviews, false);

        Assert.Equal(HttpStatusCode.OK, await Send(app.CreateClient(), "GET", "/coach/reviews", null));
    }

    // ---- Changing a switch ----

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"on":null}""")]
    [InlineData("""{"enabled":true}""")]
    public async Task A_change_that_doesnt_say_on_or_off_is_refused(string body)
    {
        using var app = new TestApp();

        using var put = await app.CreateClient().PutAsync("/features/picks", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.True(app.Get<FeatureSwitches>().IsOn(Feature.Picks));
    }

    // "Turn all off" on the Settings tab sends every change at the same moment.
    [Fact]
    public async Task Turning_all_off_at_once_saves_every_switch()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        var answers = await Task.WhenAll(FeatureSwitches.All.Select(f => http.PutAsJsonAsync($"/features/{f.Key}", new { on = false })));

        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.All(new FeatureSwitches(Path.Combine(app.Folder, "features.json")).Snapshot(), f => Assert.False(f.Value));
    }

    [Fact]
    public async Task Item_reader_gets_targets_in_a_match_only_while_on()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi());
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = ["32"] });

        async Task<bool> InGame() => (await (await http.GetAsync("/detect/items/targets")).Json()).GetProperty("in_game").GetBoolean();

        Assert.True(await InGame());
        app.Get<FeatureSwitches>().Set(Feature.ScreenItems, false);
        Assert.False(await InGame());
    }

    // ---- The pages ----

    // on("typo") counts as on and .off-typo never matches, so a misspelled key would go unnoticed.
    [Theory]
    [InlineData("/index.html")]
    [InlineData("/overlay.html")]
    public async Task Pages_only_use_feature_keys_that_exist(string page)
    {
        using var app = new TestApp();
        var html = await app.CreateClient().GetStringAsync(page);

        var keys = Regex.Matches(html, """\bon\("([a-z_]+)"\)|body\.off-([a-z_]+)|data-off="?([a-z_]+)""")
            .Select(m => m.Groups.Values.Skip(1).First(g => g.Success).Value).ToHashSet();

        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.True(FeatureSwitches.IsKnown(k), $"{page} uses unknown feature '{k}'"));
    }

    // ---- Live tips, switched during a match ----

    private sealed class TipMatch
    {
        public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
        public FeatureSwitches Switches { get; } = new();
        public LiveTipFeed Feed { get; } = new();
        public FakeCoach Llm { get; } = new();
        public LiveCoach Coach { get; }
        public LiveCoachService Service { get; }
        private readonly GameStateStore _game = new();

        public TipMatch()
        {
            var repo = new DotaDataRepository();
            repo.Replace(TestData.Data());
            Coach = new LiveCoach(Llm, new CoachOptions(), Feed, Time);
            Service = new LiveCoachService(Coach, new CoachOptions(), _game, new CurrentDraft(), new EnemyItemLog(),
                new ItemSuggester(repo), repo, Time, NullLogger<LiveCoachService>.Instance, Switches);
        }

        /// <summary>Dota sends a state, and the loop gets the time to look at it.</summary>
        public async Task Play(int clock, int deaths, string matchId = "1", int? roshanKilledAt = null)
        {
            _game.Update(new GameState
            {
                Map = new MapState { Matchid = matchId, GameState = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", ClockTime = clock, GameTime = clock },
                Player = new PlayerState { Deaths = deaths, Gold = 0 },
                Hero = new HeroState { Name = "npc_dota_hero_legion_commander", Level = 5 },
                Events = roshanKilledAt is { } t ? [new() { EventType = "roshan_killed", GameTime = t }] : null,
            }, "{}", Time.GetUtcNow());
            for (var i = 0; i < 3; i++)
            {
                Time.Advance(TimeSpan.FromSeconds(2));
                await Task.Delay(30);
            }
        }
    }

    // Deaths spread over 25 minutes must not become "3 deaths in 1 min" when tips are turned on again.
    [Fact]
    public async Task Turning_live_tips_on_again_doesnt_count_old_deaths_as_new()
    {
        var match = new TipMatch();
        await match.Service.StartAsync(CancellationToken.None);
        await match.Play(clock: 60, deaths: 0);

        match.Switches.Set(Feature.LiveTips, false);
        await match.Play(clock: 100, deaths: 1);
        await match.Play(clock: 800, deaths: 2);
        await match.Play(clock: 1500, deaths: 3);
        match.Switches.Set(Feature.LiveTips, true);
        await match.Play(clock: 1560, deaths: 3);

        Assert.DoesNotContain(match.Feed.All, t => t.Kind == TipKind.RepeatedDeaths);
        await match.Service.StopAsync(CancellationToken.None);
    }

    // "In-game questions" tells the coach about Roshan, so it must not depend on the Live tips switch.
    [Fact]
    public async Task Roshan_kills_are_known_for_questions_while_live_tips_are_off()
    {
        var match = new TipMatch();
        match.Switches.Set(Feature.LiveTips, false);
        await match.Service.StartAsync(CancellationToken.None);

        await match.Play(clock: 1200, deaths: 0, roshanKilledAt: 1200);
        Assert.Equal([1200], match.Coach.RoshanKills);

        // And a new match forgets them.
        await match.Play(clock: 60, deaths: 0, matchId: "2");
        Assert.Empty(match.Coach.RoshanKills);
        await match.Service.StopAsync(CancellationToken.None);
    }
}
