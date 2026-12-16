using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class LiveTipTests
{
    // A running match at the given clock time. Game time is 90 seconds ahead of the clock, as in real games.
    private static GameState State(int clock, int deaths = 0, int level = 5, int gold = 500, int? buyback = null,
        string[]? items = null, List<GsiEvent>? events = null, string matchId = "1") => new()
    {
        Map = new MapState { Matchid = matchId, ClockTime = clock, GameTime = clock + 90, GameState = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS" },
        Player = new PlayerState { Deaths = deaths, Gold = gold },
        Hero = new HeroState { Name = "npc_dota_hero_axe", Level = level, Alive = true, BuybackCost = buyback },
        Items = (items ?? []).Select((name, i) => (name, i)).ToDictionary(x => $"slot{x.i}", x => new ItemState { Name = x.name }),
        Events = events,
    };

    private static readonly Dictionary<string, int> Costs = new() { ["item_black_king_bar"] = 4050, ["item_magic_wand"] = 450 };

    private static LiveContext Context(ItemSuggestion[]? items = null, params EnemyThreatInfo[] enemies) =>
        new("Axe", enemies, items ?? [], name => Costs.TryGetValue(name, out var c) ? c : null);

    private static readonly EnemyThreatInfo Lion = new("Lion", ["magic damage", "disables"]);
    private static readonly EnemyThreatInfo Riki = new("Riki", ["invisible"]);

    [Fact]
    public void Three_deaths_in_ten_minutes_give_a_tip_with_the_dangerous_enemies_and_counters()
    {
        var rules = new LiveTipRules();
        var bkb = new ItemSuggestion("black_king_bar", "Black King Bar", 4050, 4050, false, 1, ["vs Lion (magic damage, disables)"]);
        var context = Context([bkb], Lion);

        rules.Observe(State(300, deaths: 0), context);
        rules.Observe(State(400, deaths: 1), context);
        Assert.DoesNotContain(rules.Observe(State(500, deaths: 2), context), t => t.Kind == TipKind.RepeatedDeaths);
        var tip = Assert.Single(rules.Observe(State(700, deaths: 3), context), t => t.Kind == TipKind.RepeatedDeaths);

        Assert.Equal(3, tip.Priority);
        Assert.Contains(tip.Facts, f => f.Contains("died 3 times in the last 6 minutes"));
        Assert.Contains(tip.Facts, f => f.Contains("Lion (magic damage, disables)"));
        Assert.Contains("Black King Bar", tip.Fallback);
    }

    [Fact]
    public void Deaths_far_apart_give_no_tip()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(0), Context());
        rules.Observe(State(100, deaths: 1), Context());
        rules.Observe(State(800, deaths: 2), Context());

        Assert.DoesNotContain(rules.Observe(State(1500, deaths: 3), Context()), t => t.Kind == TipKind.RepeatedDeaths);
    }

    [Fact]
    public void Deaths_before_the_assistant_started_are_not_counted()
    {
        var rules = new LiveTipRules();

        Assert.DoesNotContain(rules.Observe(State(600, deaths: 5), Context()), t => t.Kind == TipKind.RepeatedDeaths);
    }

    [Fact]
    public void Roshan_respawn_window_comes_from_the_kill_event()
    {
        var rules = new LiveTipRules();
        // Killed at game time 1290 = clock 20:00.
        var kill = new List<GsiEvent> { new() { EventType = "roshan_killed", GameTime = 1290 } };

        Assert.DoesNotContain(rules.Observe(State(1300, events: kill), Context()), t => t.Kind == TipKind.Roshan);
        var tip = Assert.Single(rules.Observe(State(27 * 60 + 5, events: kill), Context()), t => t.Kind == TipKind.Roshan);

        Assert.Contains("between 28:00 and 31:00", tip.Fallback);
        Assert.Equal([1200], rules.RoshanKills);
    }

    [Fact]
    public void Invisible_enemies_without_detection_give_a_detection_tip_after_eight_minutes()
    {
        var rules = new LiveTipRules();

        Assert.DoesNotContain(rules.Observe(State(5 * 60), Context(null, Riki)), t => t.Kind == TipKind.Detection);
        Assert.Contains(rules.Observe(State(9 * 60), Context(null, Riki)), t => t.Kind == TipKind.Detection);
        Assert.DoesNotContain(rules.Observe(State(9 * 60, items: ["item_dust"]), Context(null, Riki)), t => t.Kind == TipKind.Detection);
    }

    [Fact]
    public void Buyback_reminder_only_late_and_when_short_of_gold()
    {
        var rules = new LiveTipRules();

        Assert.DoesNotContain(rules.Observe(State(20 * 60, gold: 100, buyback: 1500), Context()), t => t.Kind == TipKind.Buyback);
        Assert.DoesNotContain(rules.Observe(State(35 * 60, gold: 2000, buyback: 1500), Context()), t => t.Kind == TipKind.Buyback);
        var tip = Assert.Single(rules.Observe(State(35 * 60, gold: 900, buyback: 1500), Context()), t => t.Kind == TipKind.Buyback);
        Assert.Contains("1500", tip.Fallback);
    }

    [Fact]
    public void Level_six_and_a_big_item_are_power_spikes()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(400, level: 5, items: ["item_magic_wand"]), Context());

        var tips = rules.Observe(State(500, level: 6, items: ["item_magic_wand", "item_black_king_bar"]), Context());

        Assert.Contains(tips, t => t.Key == "level-6");
        Assert.Contains(tips, t => t.Key == "item-item_black_king_bar" && t.Fallback.StartsWith("Black King Bar"));
        Assert.DoesNotContain(tips, t => t.Key == "item-item_magic_wand");
    }

    [Fact]
    public void Affordable_top_item_gives_a_tip_once_it_is_marked_given()
    {
        var rules = new LiveTipRules();
        var bkb = new ItemSuggestion("black_king_bar", "Black King Bar", 4050, 4050, true, 1, ["vs Lion (disables)"]);

        var tip = Assert.Single(rules.Observe(State(900, gold: 4100), Context([bkb])), t => t.Kind == TipKind.AffordItem);
        rules.MarkGiven(tip);

        Assert.DoesNotContain(rules.Observe(State(905, gold: 4100), Context([bkb])), t => t.Kind == TipKind.AffordItem);
    }

    [Fact]
    public void A_new_match_resets_given_tips()
    {
        var rules = new LiveTipRules();
        var bkb = new ItemSuggestion("black_king_bar", "Black King Bar", 4050, 4050, true, 1, ["popular"]);
        rules.MarkGiven(rules.Observe(State(900, gold: 4100), Context([bkb]))[0]);

        Assert.Contains(rules.Observe(State(900, gold: 4100, matchId: "2"), Context([bkb])), t => t.Kind == TipKind.AffordItem);
    }

    [Fact]
    public void Urgent_tips_come_first()
    {
        var rules = new LiveTipRules();
        var bkb = new ItemSuggestion("black_king_bar", "Black King Bar", 4050, 4050, true, 1, ["vs Lion (disables)"]);
        rules.Observe(State(100, deaths: 0), Context([bkb], Lion));
        rules.Observe(State(200, deaths: 2), Context([bkb], Lion));

        var tips = rules.Observe(State(300, deaths: 3, gold: 4100), Context([bkb], Lion));

        Assert.Equal(TipKind.RepeatedDeaths, tips[0].Kind);
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(1690, "28:10")]
    [InlineData(-75, "-1:15")]
    public void Clock_formats_minutes_and_seconds(int seconds, string expected) =>
        Assert.Equal(expected, LiveTipRules.Clock(seconds));

    // ---- LiveCoach: rate limit, model and fallback ----

    private sealed class FakeLlm(string? answer) : ICoachLlm
    {
        public int Calls { get; private set; }
        public string Provider => "Fake";
        public bool IsConfigured => true;
        public string SetupHint => "";
        public LlmCall Fast => new("fake", 100, null);
        public LlmCall Smart => Fast;

        public Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
        {
            Calls++;
            return answer is null ? throw new HttpRequestException("down") : Task.FromResult(answer);
        }
    }

    // A clock the test moves by hand.
    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-15T20:00:00Z");
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private static readonly ItemSuggestion Bkb = new("black_king_bar", "Black King Bar", 4050, 4050, true, 1, ["popular"]);
    private static readonly ItemSuggestion Blink = new("blink", "Blink Dagger", 2250, 2250, true, 1, ["popular"]);

    [Fact]
    public async Task Coach_gives_one_tip_then_waits_for_the_interval()
    {
        var time = new ManualTime();
        var feed = new LiveTipFeed();
        var llm = new FakeLlm("\"Buy Black King Bar now.\"\nIt blocks magic.");
        var coach = new LiveCoach(llm, new CoachOptions { TipIntervalSeconds = 120 }, feed, time);

        var first = await coach.StepAsync(State(900, gold: 4100), Context([Bkb]), CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(60));
        var tooSoon = await coach.StepAsync(State(960, gold: 4100), Context([Blink]), CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(61));
        // 181 game seconds after the first: past the interval and the affordable-item cooldown (3 minutes).
        var later = await coach.StepAsync(State(1081, gold: 4100), Context([Blink]), CancellationToken.None);

        Assert.Equal("Buy Black King Bar now.", first!.Text);
        Assert.True(first.FromModel);
        Assert.Null(tooSoon);
        Assert.NotNull(later);
        Assert.Equal(2, feed.All.Count);
        Assert.Equal(2, llm.Calls);
    }

    [Fact]
    public async Task Coach_uses_the_plain_tip_when_the_model_fails()
    {
        var coach = new LiveCoach(new FakeLlm(null), new CoachOptions(), new LiveTipFeed(), new ManualTime());

        var tip = await coach.StepAsync(State(900, gold: 4100), Context([Bkb]), CancellationToken.None);

        Assert.Equal("You can buy Black King Bar now.", tip!.Text);
        Assert.False(tip.FromModel);
    }

    [Fact]
    public async Task Coach_clears_old_tips_when_a_new_match_starts()
    {
        var feed = new LiveTipFeed();
        var time = new ManualTime();
        var coach = new LiveCoach(new FakeLlm("Tip."), new CoachOptions(), feed, time);
        await coach.StepAsync(State(900, gold: 4100), Context([Bkb]), CancellationToken.None);

        await coach.StepAsync(State(10, matchId: "2"), Context(), CancellationToken.None);

        Assert.Empty(feed.All);
    }
}
