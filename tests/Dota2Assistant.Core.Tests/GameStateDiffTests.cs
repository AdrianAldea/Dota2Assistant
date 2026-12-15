using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Core.Tests;

public class GameStateDiffTests
{
    private static GameState WithItems(params (string Slot, string Name)[] items) => new()
    {
        Items = items.ToDictionary(i => i.Slot, i => new ItemState { Name = i.Name }),
    };

    [Fact]
    public void Phase_change_is_reported()
    {
        var before = new GameState { Map = new MapState { GameState = "DOTA_GAMERULES_STATE_HERO_SELECTION" } };
        var after = new GameState { Map = new MapState { GameState = "DOTA_GAMERULES_STATE_PRE_GAME" } };

        var events = GameStateDiff.Compare(before, after);

        Assert.Contains(new MatchPhaseChanged("DOTA_GAMERULES_STATE_HERO_SELECTION", "DOTA_GAMERULES_STATE_PRE_GAME"), events);
    }

    [Fact]
    public void Hero_pick_is_reported_once_and_level_1_is_not_a_level_up()
    {
        var before = new GameState { Hero = new HeroState { Name = "" } };
        var after = new GameState { Hero = new HeroState { Name = "npc_dota_hero_axe", Level = 1 } };

        var events = GameStateDiff.Compare(before, after);

        Assert.Equal(new GameEvent[] { new HeroPicked("npc_dota_hero_axe") }, events);
        Assert.Empty(GameStateDiff.Compare(after, after));
    }

    [Fact]
    public void Level_up_is_reported()
    {
        var before = new GameState { Hero = new HeroState { Name = "npc_dota_hero_axe", Level = 5 } };
        var after = before with { Hero = before.Hero with { Level = 6 } };

        Assert.Equal(new GameEvent[] { new HeroLeveledUp(6) }, GameStateDiff.Compare(before, after));
    }

    [Fact]
    public void Bought_and_sold_items_are_reported()
    {
        var before = WithItems(("slot0", "item_magic_wand"), ("slot1", "item_boots"));
        var after = WithItems(("slot0", "item_magic_wand"), ("slot1", "item_phase_boots"), ("slot2", "empty"));

        var events = GameStateDiff.Compare(before, after);

        Assert.Equal(2, events.Count);
        Assert.Contains(new ItemAcquired("slot1", "item_phase_boots"), events);
        Assert.Contains(new ItemLost("slot1", "item_boots"), events);
    }

    [Fact]
    public void Moving_an_item_between_slots_is_not_a_change()
    {
        var before = WithItems(("slot0", "item_blink"), ("slot1", "empty"));
        var after = WithItems(("slot0", "empty"), ("slot1", "item_blink"));

        Assert.Empty(GameStateDiff.Compare(before, after));
    }

    [Fact]
    public void Sample_payload_parses()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "in-game.json"));

        var state = GsiJson.Parse(json)!;

        Assert.Equal("npc_dota_hero_axe", state.Hero!.Name);
        Assert.Equal(10, state.Hero.Level);
        Assert.Equal(1845, state.Player!.Gold);
        Assert.Equal("DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", state.Map!.GameState);
        Assert.Equal("item_blink", state.Items!["slot0"].Name);
        Assert.True(state.Items["slot4"].IsEmpty);
        Assert.Equal(12, state.Items["slot3"].Charges);
    }
}

public class GameStateStoreTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static GameState InMatch(string matchId) => new() { Map = new MapState { Matchid = matchId, GameState = "DOTA_GAMERULES_STATE_HERO_SELECTION" } };

    [Fact]
    public void A_different_match_id_after_menus_is_a_new_match()
    {
        var store = new GameStateStore();
        store.Update(InMatch("100"), "{}", Now);
        store.Update(new GameState(), "{}", Now); // menus: no map section

        var events = store.Update(InMatch("200"), "{}", Now);

        Assert.Contains(new NewMatchStarted("200"), events);
    }

    [Fact]
    public void The_first_match_seen_and_the_same_match_again_are_not_new()
    {
        var store = new GameStateStore();

        Assert.DoesNotContain(store.Update(InMatch("100"), "{}", Now), e => e is NewMatchStarted);
        Assert.DoesNotContain(store.Update(new GameState(), "{}", Now), e => e is NewMatchStarted);
        Assert.DoesNotContain(store.Update(InMatch("100"), "{}", Now), e => e is NewMatchStarted);
        Assert.DoesNotContain(store.Update(InMatch("0"), "{}", Now), e => e is NewMatchStarted);
    }
}
