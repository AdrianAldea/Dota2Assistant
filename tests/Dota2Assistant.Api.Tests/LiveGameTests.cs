using Dota2Assistant.Api.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Api.Tests;

public class LiveGameTests
{
    private static DotaDataRepository Repo()
    {
        var repo = new DotaDataRepository();
        repo.Replace(TestData.Data());
        return repo;
    }

    private static GameState State(int gold = 4321, Dictionary<string, AbilityState>? abilities = null, string hero = "npc_dota_hero_legion_commander") => new()
    {
        Map = new MapState { Matchid = "1", ClockTime = 900 },
        Player = new PlayerState { Gold = gold },
        Hero = new HeroState { Name = hero },
        Abilities = abilities,
        Items = new()
        {
            ["slot0"] = new ItemState { Name = "item_blink" },
            ["slot1"] = new ItemState { Name = "empty" },
            ["stash0"] = new ItemState { Name = "item_magic_wand" },
        },
    };

    [Fact]
    public void Item_request_needs_a_hero()
    {
        Assert.Null(LiveGame.ItemRequest(null, new DraftState(), new EnemyItemLog()));
        Assert.Null(LiveGame.ItemRequest(State() with { Hero = new HeroState() }, new DraftState(), new EnemyItemLog()));
    }

    [Theory]
    [InlineData(1, 4321)]
    [InlineData(100, 4300)]
    [InlineData(250, 4250)]
    [InlineData(1000, 4000)]
    [InlineData(0, 4321)]
    public void Item_request_rounds_gold_down(int step, int expected) =>
        Assert.Equal(expected, LiveGame.ItemRequest(State(), new DraftState(), new EnemyItemLog(), step)!.Gold);

    [Fact]
    public void Item_request_takes_items_draft_and_seen_enemy_items()
    {
        var log = new EnemyItemLog();
        log.Record("1", new EnemyItemReading(TestData.Lion, ["blink"]), 600);

        var request = LiveGame.ItemRequest(State(), new DraftState { Enemies = ["Lion"] }, log, top: 8)!;

        Assert.Equal(["item_blink", "item_magic_wand"], request.OwnedItems.Order());
        Assert.Equal(["Lion"], request.Enemies);
        Assert.Equal("blink", Assert.Single(request.EnemyItems).ItemKey);
        Assert.Equal(900, request.GameTime);
        Assert.Equal(8, request.Top);
    }

    [Fact]
    public void Ultimate_comes_from_the_ability_dota_marks_as_ultimate()
    {
        var abilities = new Dictionary<string, AbilityState>
        {
            ["ability0"] = new() { Name = "legion_commander_overwhelming_odds", Ultimate = false },
            ["ability5"] = new() { Name = "legion_commander_duel", Ultimate = true },
        };

        var ultimate = LiveGame.Ultimate(State(abilities: abilities), Repo());

        Assert.StartsWith("Duel: Legion Commander and the target enemy hero are forced to attack each other", ultimate);
    }

    [Fact]
    public void Ultimate_falls_back_to_the_hero_data_without_live_abilities()
    {
        Assert.StartsWith("Finger of Death:", LiveGame.Ultimate(State(hero: "npc_dota_hero_lion"), Repo()));
    }

    [Fact]
    public void Ultimate_is_null_without_ability_data()
    {
        Assert.Null(LiveGame.Ultimate(State(hero: "npc_dota_hero_axe"), Repo()));
        Assert.Null(LiveGame.Ultimate(null, Repo()));
    }

    [Fact]
    public void Owned_items_skip_empty_slots()
    {
        Assert.Equal(2, LiveGame.OwnedItems(State()).Count);
        Assert.Empty(LiveGame.OwnedItems(null));
    }
}
