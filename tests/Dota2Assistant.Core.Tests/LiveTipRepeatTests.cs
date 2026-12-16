using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

/// <summary>
/// Tips must not repeat. In a real match 8 of 14 tips said "get detection vs Clinkz"; an ultimate tip described Duel
/// wrongly; and a buyback tip at 35:00 said "last hit and deny". These tests pin down the fixes.
/// </summary>
public class LiveTipRepeatTests
{
    private static GameState State(int clock, int deaths = 0, int level = 10, int gold = 500, int? buyback = null,
        string[]? items = null, string matchId = "1", bool alive = true) => new()
    {
        Map = new MapState { Matchid = matchId, ClockTime = clock, GameTime = clock + 90, GameState = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS" },
        Player = new PlayerState { Deaths = deaths, Gold = gold },
        Hero = new HeroState { Name = "npc_dota_hero_legion_commander", Level = level, Alive = alive, BuybackCost = buyback },
        Items = (items ?? []).Select((name, i) => (name, i)).ToDictionary(x => $"slot{x.i}", x => new ItemState { Name = x.name }),
    };

    private static readonly EnemyThreatInfo Clinkz = new("Clinkz", ["invisible", "physical burst"]);
    private static readonly ItemSuggestion Dust = new("dust", "Dust of Appearance", 80, 80, true, 1, ["vs Clinkz (invisible)"]);
    private static readonly ItemSuggestion Sentry = new("ward_sentry", "Sentry Ward", 50, 50, true, 0.9, ["vs Clinkz (invisible)"]);
    private static readonly ItemSuggestion Ghost = new("ghost", "Ghost Scepter", 1500, 1500, false, 0.8, ["vs Clinkz (physical burst)"]);
    private static readonly ItemSuggestion Bkb = new("black_king_bar", "Black King Bar", 4050, 4050, true, 1, ["popular"]);

    private const string Duel = "Duel: Legion Commander and the target enemy hero are forced to attack each other for a short duration.";

    private static LiveContext Context(ItemSuggestion[]? items = null, string? ultimate = null, params EnemyThreatInfo[] enemies) =>
        new("Legion Commander", enemies, items ?? [], _ => null, Ultimate: ultimate);

    private static bool TalksAboutDetection(TipTrigger t) =>
        t.Kind == TipKind.Detection || (t.Advises ?? []).Any(a => a is "dust" or "ward_sentry" or "gem");

    // ---- Advice memory and cooldowns ----

    [Fact]
    public void Death_tip_doesnt_repeat_detection_advice_given_a_moment_ago()
    {
        var rules = new LiveTipRules();
        var context = Context([Dust, Sentry, Ghost], null, Clinkz);
        rules.Observe(State(500), context);
        var detection = Assert.Single(rules.Observe(State(600), context), t => t.Kind == TipKind.Detection);
        rules.MarkGiven(detection);

        rules.Observe(State(620, deaths: 1), context);
        rules.Observe(State(640, deaths: 2), context);
        var deaths = Assert.Single(rules.Observe(State(660, deaths: 3), context), t => t.Kind == TipKind.RepeatedDeaths);

        // Dust and Sentries were just advised, so the death tip names the next counter instead.
        Assert.Contains("Ghost Scepter", deaths.Fallback);
        Assert.DoesNotContain(deaths.Facts, f => f.Contains("Dust"));
        Assert.Equal(["ghost"], deaths.Advises);
    }

    [Fact]
    public void Detection_tip_is_skipped_when_a_death_tip_just_advised_dust()
    {
        var rules = new LiveTipRules();
        var context = Context([Dust], null, Clinkz);
        rules.Observe(State(400), context);
        rules.Observe(State(420, deaths: 1), context);
        rules.Observe(State(440, deaths: 2), context);
        var deaths = Assert.Single(rules.Observe(State(460, deaths: 3), context), t => t.Kind == TipKind.RepeatedDeaths);
        rules.MarkGiven(deaths);

        Assert.DoesNotContain(rules.Observe(State(9 * 60), context), t => t.Kind == TipKind.Detection);
        // Ten minutes after the advice it may come again.
        Assert.Contains(rules.Observe(State(460 + LiveTipRules.AdviceMemorySeconds + 1), context), t => t.Kind == TipKind.Detection);
    }

    [Fact]
    public void Two_tips_of_the_same_kind_wait_for_the_kind_cooldown()
    {
        var rules = new LiveTipRules();
        var context = Context([Bkb]);
        rules.MarkGiven(Assert.Single(rules.Observe(State(900, gold: 4100), context), t => t.Kind == TipKind.AffordItem));

        // A different item is affordable a minute later: still the same kind of tip, so it waits.
        var blink = new ItemSuggestion("blink", "Blink Dagger", 2250, 2250, true, 1, ["popular"]);
        Assert.DoesNotContain(rules.Observe(State(960, gold: 4100), Context([blink])), t => t.Kind == TipKind.AffordItem);
        Assert.Contains(rules.Observe(State(900 + LiveTipRules.KindCooldownSeconds[TipKind.AffordItem], gold: 4100), Context([blink])),
            t => t.Kind == TipKind.AffordItem);
    }

    [Fact]
    public void Affordable_item_already_advised_by_another_tip_is_not_repeated()
    {
        var rules = new LiveTipRules();
        var lion = new EnemyThreatInfo("Lion", ["disables"]);
        var bkb = Bkb with { Reasons = ["vs Lion (disables)"] };
        var context = Context([bkb], null, lion);
        rules.Observe(State(300), context);
        rules.Observe(State(320, deaths: 1), context);
        rules.Observe(State(340, deaths: 2), context);
        var deaths = rules.Observe(State(360, deaths: 3, gold: 4100), context).First(t => t.Kind == TipKind.RepeatedDeaths);
        rules.MarkGiven(deaths);

        Assert.DoesNotContain(rules.Observe(State(380, deaths: 3, gold: 4100), context), t => t.Kind == TipKind.AffordItem);
    }

    [Fact]
    public void Every_tip_kind_has_a_cooldown_entry()
    {
        foreach (var kind in Enum.GetValues<TipKind>())
            Assert.True(LiveTipRules.KindCooldownSeconds.ContainsKey(kind) || kind == TipKind.EnemyItem, $"{kind} has no cooldown");
        Assert.True(LiveTipRules.KindCooldownSeconds[TipKind.Detection] >= 10 * 60);
    }

    [Fact]
    public void A_new_match_clears_cooldowns_and_advice()
    {
        var rules = new LiveTipRules();
        rules.MarkGiven(Assert.Single(rules.Observe(State(900, gold: 4100), Context([Bkb])), t => t.Kind == TipKind.AffordItem));

        Assert.Contains(rules.Observe(State(910, gold: 4100, matchId: "2"), Context([Bkb])), t => t.Kind == TipKind.AffordItem);
    }

    /// <summary>The real match: Clinkz on the enemy team, many deaths, a tip whenever the coach allows one.</summary>
    [Fact]
    public async Task A_whole_match_against_clinkz_mentions_detection_at_most_a_few_times()
    {
        var time = new ManualTime();
        var feed = new LiveTipFeed();
        var coach = new LiveCoach(new FailingLlm(), new CoachOptions { TipIntervalSeconds = 120 }, feed, time);
        var context = Context([Dust, Sentry, Ghost, Bkb], Duel, Clinkz);

        var deaths = 0;
        for (var clock = 0; clock <= 45 * 60; clock += 20)
        {
            // A death every 2 minutes from minute 5: a bad game, like the one that showed the problem.
            if (clock >= 300 && clock % 120 == 0) deaths++;
            await coach.StepAsync(State(clock, deaths: deaths, level: Math.Min(25, 1 + clock / 100), gold: 600), context, CancellationToken.None);
            time.Advance(TimeSpan.FromSeconds(20));
        }

        var tips = feed.All;
        var detection = tips.Count(t => t.Text.Contains("Dust", StringComparison.Ordinal) || t.Text.Contains("Sentry", StringComparison.Ordinal)
                                        || t.Text.Contains("detection", StringComparison.OrdinalIgnoreCase));
        Assert.True(tips.Count >= 5, $"only {tips.Count} tips");
        Assert.True(detection <= 4, $"{detection} of {tips.Count} tips were about detection");
        Assert.True(detection * 2 < tips.Count, $"{detection} of {tips.Count} tips were about detection");
        // Held-back power spikes still get their turn between the death tips.
        Assert.Contains(tips, t => t.Kind == TipKind.PowerSpike && t.Text.Contains("Duel"));
    }

    // ---- Power spikes that had to wait ----

    [Fact]
    public void Level_six_waits_for_its_turn_instead_of_being_lost()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(400, level: 5), Context());

        var first = rules.Observe(State(402, level: 6), Context());
        Assert.Contains(first, t => t.Key == "level-6");

        // Not given now (another tip went first): it still comes back a little later.
        Assert.Contains(rules.Observe(State(430, level: 6), Context()), t => t.Key == "level-6");
    }

    [Fact]
    public void A_waiting_power_spike_expires()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(400, level: 5), Context());
        rules.Observe(State(402, level: 6), Context());

        Assert.DoesNotContain(rules.Observe(State(402 + LiveTipRules.PendingSeconds + 1, level: 6), Context()), t => t.Key == "level-6");
    }

    [Fact]
    public void A_given_power_spike_does_not_come_back()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(400, level: 5), Context());
        rules.MarkGiven(rules.Observe(State(402, level: 6), Context()).Single(t => t.Key == "level-6"));

        Assert.DoesNotContain(rules.Observe(State(410, level: 6), Context()), t => t.Key == "level-6");
    }

    [Fact]
    public async Task Coach_gives_the_held_back_level_six_tip_after_the_interval()
    {
        var time = new ManualTime();
        var coach = new LiveCoach(new FailingLlm(), new CoachOptions { TipIntervalSeconds = 30 }, new LiveTipFeed(), time);
        var bkb = Bkb;
        await coach.StepAsync(State(395, level: 5), Context(), CancellationToken.None);
        var afford = await coach.StepAsync(State(400, level: 5, gold: 4100), Context([bkb]), CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(10));
        var tooSoon = await coach.StepAsync(State(410, level: 6), Context(), CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(25));
        var later = await coach.StepAsync(State(435, level: 6), Context(), CancellationToken.None);

        Assert.Equal(TipKind.AffordItem, afford!.Kind);
        Assert.Null(tooSoon);
        Assert.Equal(TipKind.PowerSpike, later!.Kind);
    }

    // ---- Real ability descriptions ----

    [Fact]
    public void Level_six_tip_carries_the_ultimate_as_dota_describes_it()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(400, level: 5), Context(ultimate: Duel));

        var tip = rules.Observe(State(402, level: 6), Context(ultimate: Duel)).Single(t => t.Key == "level-6");

        Assert.Contains(tip.Facts, f => f.Contains("forced to attack each other"));
        Assert.Contains(tip.Facts, f => f.Contains("only as written above"));
        Assert.Equal("Level 6: Duel is ready. Look for a fight with your team.", tip.Fallback);
    }

    [Fact]
    public void Level_twelve_says_the_ultimate_got_stronger()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(1000, level: 11), Context(ultimate: Duel));

        var tip = rules.Observe(State(1002, level: 12), Context(ultimate: Duel)).Single(t => t.Key == "level-12");

        Assert.Contains("Duel is stronger", tip.Fallback);
        Assert.Contains(tip.Facts, f => f.Contains("got stronger"));
    }

    [Fact]
    public void Without_ability_data_the_level_tip_stays_general()
    {
        var rules = new LiveTipRules();
        rules.Observe(State(400, level: 5), Context());

        var tip = rules.Observe(State(402, level: 6), Context()).Single(t => t.Key == "level-6");

        Assert.Equal("Level 6: your ultimate is stronger. Look for a fight with your team.", tip.Fallback);
        Assert.DoesNotContain(tip.Facts, f => f.Contains("as Dota describes it"));
    }

    // ---- Game phase ----

    [Theory]
    [InlineData(0, "laning stage")]
    [InlineData(9 * 60 + 59, "laning stage")]
    [InlineData(10 * 60, "mid game")]
    [InlineData(24 * 60, "mid game")]
    [InlineData(25 * 60, "late game")]
    [InlineData(60 * 60, "late game")]
    public void Phase_follows_the_clock(int clock, string phase) => Assert.Equal(phase, LiveTipRules.Phase(clock));

    [Theory]
    [InlineData("Focus on last hitting and denying to catch up.", 35 * 60, false)]
    [InlineData("Last-hit creeps and keep your buyback gold.", 35 * 60, false)]
    [InlineData("Deny your ranged creep.", 12 * 60, false)]
    [InlineData("Keep 2,100 gold for buyback before you spend it.", 35 * 60, true)]
    [InlineData("Push the safe lane with your team, then smoke to Roshan.", 30 * 60, true)]
    [InlineData("Focus on last hitting and denying.", 5 * 60, true)]
    public void Laning_advice_only_fits_the_laning_stage(string tip, int clock, bool fits) =>
        Assert.Equal(fits, LiveTipRules.FitsPhase(tip, clock));

    [Fact]
    public void Live_tip_prompt_gives_the_phase_and_the_tips_already_given()
    {
        var trigger = new TipTrigger(TipKind.Buyback, "buyback-7", ["Buyback costs 2100 gold and I have 900."], "Keep gold for buyback.", 2);
        var given = new[]
        {
            new LiveTip(DateTimeOffset.UnixEpoch, 1900, TipKind.Detection, "Carry Dust against Clinkz.", true),
            new LiveTip(DateTimeOffset.UnixEpoch, 2000, TipKind.PowerSpike, "Duel the Clinkz when he shows.", true),
        };

        var prompt = CoachPrompts.ForLiveTip(trigger, 35 * 60, given);

        Assert.Contains("Game clock 35:00: late game.", prompt);
        Assert.Contains("no advice about last hits, denies or the lane", prompt);
        Assert.Contains("don't repeat them: 31:40 Carry Dust against Clinkz. | 33:20 Duel the Clinkz when he shows.", prompt);
        Assert.Contains("phase", CoachPrompts.LiveSystem);
    }

    [Fact]
    public void Early_tip_prompt_doesnt_rule_out_laning_advice()
    {
        var trigger = new TipTrigger(TipKind.RepeatedDeaths, "deaths-3", ["I died 3 times."], "Play safer.", 3);

        var prompt = CoachPrompts.ForLiveTip(trigger, 6 * 60);

        Assert.Contains("laning stage", prompt);
        Assert.DoesNotContain("laning stage is over", prompt);
        Assert.DoesNotContain("already given", prompt);
    }

    [Fact]
    public async Task Coach_replaces_late_laning_advice_with_the_rule_text()
    {
        var coach = new LiveCoach(new FixedLlm("Focus on last hitting and denying to get your items."), new CoachOptions(), new LiveTipFeed(), new ManualTime());

        var tip = await coach.StepAsync(State(35 * 60, gold: 900, buyback: 2100), Context(), CancellationToken.None);

        Assert.Equal(TipKind.Buyback, tip!.Kind);
        Assert.False(tip.FromModel);
        Assert.Equal("Keep 2100 gold for buyback before you spend it all.", tip.Text);
    }

    [Fact]
    public async Task Coach_keeps_good_late_game_advice_from_the_model()
    {
        var coach = new LiveCoach(new FixedLlm("Keep buyback gold and farm the jungle safely."), new CoachOptions(), new LiveTipFeed(), new ManualTime());

        var tip = await coach.StepAsync(State(35 * 60, gold: 900, buyback: 2100), Context(), CancellationToken.None);

        Assert.True(tip!.FromModel);
        Assert.Equal("Keep buyback gold and farm the jungle safely.", tip.Text);
    }

    [Fact]
    public async Task Coach_falls_back_on_any_model_error()
    {
        var coach = new LiveCoach(new ThrowingLlm(new InvalidOperationException("odd answer")), new CoachOptions(), new LiveTipFeed(), new ManualTime());

        var tip = await coach.StepAsync(State(900, gold: 4100), Context([Bkb]), CancellationToken.None);

        Assert.False(tip!.FromModel);
        Assert.Equal("You can buy Black King Bar now.", tip.Text);
    }

    [Fact]
    public async Task Coach_sends_the_phase_and_earlier_tips_to_the_model()
    {
        var llm = new FixedLlm("Buy it.");
        var time = new ManualTime();
        var coach = new LiveCoach(llm, new CoachOptions { TipIntervalSeconds = 10 }, new LiveTipFeed(), time);
        await coach.StepAsync(State(900, gold: 4100), Context([Bkb]), CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(5));

        await coach.StepAsync(State(35 * 60, gold: 900, buyback: 2100), Context(), CancellationToken.None);

        Assert.Contains("late game", llm.LastPrompt);
        Assert.Contains("15:00 Buy it.", llm.LastPrompt);
    }

    [Fact]
    public async Task Roshan_kills_are_a_copy_safe_to_read_while_the_loop_runs()
    {
        var coach = new LiveCoach(new FailingLlm(), new CoachOptions(), new LiveTipFeed(), new ManualTime());
        var state = State(1300) with { Events = [new GsiEvent { EventType = "roshan_killed", GameTime = 1290 }] };

        var before = coach.RoshanKills;
        await coach.StepAsync(state, Context(), CancellationToken.None);

        Assert.Empty(before);
        Assert.Equal([1200], coach.RoshanKills);
    }

    // ---- Fakes ----

    private sealed class FailingLlm : ICoachLlm
    {
        public string Provider => "Fake";
        public bool IsConfigured => true;
        public string SetupHint => "";
        public LlmCall Fast => new("fake", 100, null);
        public LlmCall Smart => Fast;
        public Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null) =>
            throw new HttpRequestException("down");
    }

    private sealed class ThrowingLlm(Exception error) : ICoachLlm
    {
        public string Provider => "Fake";
        public bool IsConfigured => true;
        public string SetupHint => "";
        public LlmCall Fast => new("fake", 100, null);
        public LlmCall Smart => Fast;
        public Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null) => throw error;
    }

    private sealed class FixedLlm(string answer) : ICoachLlm
    {
        public string LastPrompt { get; private set; } = "";
        public string Provider => "Fake";
        public bool IsConfigured => true;
        public string SetupHint => "";
        public LlmCall Fast => new("fake", 100, null);
        public LlmCall Smart => Fast;
        public Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
        {
            LastPrompt = prompt;
            return Task.FromResult(answer);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-15T20:00:00Z");
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
