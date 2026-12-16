using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class GameQuestionTests
{
    private static string Name(string gsi) => gsi switch
    {
        "item_blink" => "Blink Dagger",
        "item_magic_wand" => "Magic Wand",
        _ => gsi,
    };

    [Fact]
    public void Facts_describe_the_live_game()
    {
        var state = new GameState
        {
            Map = new MapState { ClockTime = 1385, Daytime = false },
            Player = new PlayerState { Kills = 3, Deaths = 4, Assists = 6, LastHits = 120, Gpm = 410, Gold = 1900 },
            Hero = new HeroState { Name = "npc_dota_hero_axe", Level = 14, Alive = true, HealthPercent = 80, ManaPercent = 40, AghanimsShard = true },
            Items = new()
            {
                ["slot0"] = new ItemState { Name = "item_blink" },
                ["slot1"] = new ItemState { Name = "empty" },
                ["stash0"] = new ItemState { Name = "item_magic_wand" },
            },
        };
        var items = new ItemSuggestions("Axe", GameStage.Mid, 1900,
            [new EnemyThreatInfo("Lion", ["magic damage", "disables"]), new EnemyThreatInfo("Sven", [])],
            [new ItemSuggestion("black_king_bar", "Black King Bar", 4050, 4050, false, 1, ["vs Lion (disables)"])]);
        var tips = new[] { new LiveTip(DateTimeOffset.UnixEpoch, 1200, TipKind.PowerSpike, "Blink done: initiate.", true) };

        var facts = string.Join("\n", GameQuestion.Facts(state, items, ["Lina"], [900], tips, Name));

        Assert.Contains("I'm playing Axe, level 14. Game clock 23:05, night.", facts);
        Assert.Contains("K/D/A 3/4/6, last hits 120, GPM 410, gold 1900.", facts);
        Assert.Contains("Health 80%, mana 40%.", facts);
        Assert.Contains("My items: Blink Dagger.", facts); // the stash isn't on the hero
        Assert.Contains("Aghanim's: Shard.", facts);
        Assert.Contains("My teammates: Lina.", facts);
        Assert.Contains("Enemies: Lion (magic damage, disables); Sven.", facts);
        Assert.Contains("Black King Bar (4050 gold left: vs Lion (disables))", facts);
        Assert.Contains("Roshan was last killed at 15:00; it respawns between 23:00 and 26:00.", facts);
        Assert.Contains("20:00 Blink done: initiate.", facts);
    }

    [Fact]
    public void Dead_hero_shows_respawn_and_buyback()
    {
        var state = new GameState { Hero = new HeroState { Name = "npc_dota_hero_axe", Alive = false, RespawnSeconds = 42, BuybackCost = 1800 } };

        var facts = GameQuestion.Facts(state, null, [], [], [], Name);

        Assert.Contains("I'm dead, respawning in 42 seconds. Buyback costs 1800.", facts);
    }

    [Fact]
    public void Without_a_game_the_answer_is_general()
    {
        var facts = GameQuestion.Facts(null, null, [], [], [], Name);

        Assert.Equal(["No live game: Dota 2 hasn't reported a hero. Answer in general terms."], facts);
    }

    [Fact]
    public void Question_prompt_puts_the_question_last()
    {
        var prompt = CoachPrompts.ForQuestion("  what next?  ", ["Fact one.", "Fact two."]);

        Assert.Equal("Live game:\n- Fact one.\n- Fact two.\n\nMy question: what next?", prompt);
    }
}
