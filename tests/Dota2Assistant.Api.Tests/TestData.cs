using Dota2Assistant.Core.Data;

namespace Dota2Assistant.Api.Tests;

/// <summary>A few heroes and items with made-up numbers: enough for every endpoint, small enough to reason about.</summary>
public static class TestData
{
    public const int Axe = 2, Lion = 26, Riki = 32, Clinkz = 56, Legion = 104;

    public static Hero H(int id, string key, string name, params string[] roles) =>
        new() { Id = id, Name = "npc_dota_hero_" + key, LocalizedName = name, Roles = roles, PubPicks = 1000, PubWins = 500 };

    public static Item I(int id, string key, string name, int cost, string qual = "rare", params string[] components) =>
        new() { Id = id, Key = key, DisplayName = name, Cost = cost, Qual = qual, Components = components };

    public static DotaData Data()
    {
        var heroes = new List<Hero>
        {
            H(Axe, "axe", "Axe", "Initiator", "Durable"),
            H(Lion, "lion", "Lion", "Support", "Disabler"),
            H(Riki, "riki", "Riki", "Carry", "Escape"),
            H(Clinkz, "clinkz", "Clinkz", "Carry", "Escape"),
            H(Legion, "legion_commander", "Legion Commander", "Carry", "Initiator"),
        };
        var items = new List<Item>
        {
            I(1, "blink", "Blink Dagger", 2250, "component"),
            I(116, "black_king_bar", "Black King Bar", 4050, "rare", "ogre_axe", "mithril_hammer"),
            I(40, "dust", "Dust of Appearance", 80, "consumable"),
            I(43, "ward_sentry", "Sentry Ward", 50, "consumable"),
            I(36, "magic_wand", "Magic Wand", 450, "common"),
            I(22, "ogre_axe", "Ogre Axe", 1000, "component"),
            I(23, "mithril_hammer", "Mithril Hammer", 1600, "component"),
            I(37, "ghost", "Ghost Scepter", 1500, "rare"),
            I(48, "travel_boots", "Boots of Travel", 2500, "common"),
        };
        // Everyone wins half their games against everyone, except Legion Commander, who beats Riki.
        var matchups = heroes.ToDictionary(h => h.Id, h => heroes.Where(e => e.Id != h.Id).Select(e =>
            (h.Id, e.Id) switch
            {
                (Legion, Riki) => new Matchup(e.Id, 400, 260),
                (Riki, Legion) => new Matchup(e.Id, 400, 140),
                _ => new Matchup(e.Id, 200, 100),
            }).ToList());
        var build = new ItemBuild
        {
            Start = [new(36, 50)],
            Early = [new(1, 80), new(36, 20)],
            Mid = [new(116, 70), new(1, 30)],
            Late = [new(48, 60)],
        };
        return new DotaData
        {
            Version = DotaData.CurrentVersion,
            FetchedAt = DateTimeOffset.UtcNow,
            Heroes = heroes,
            Items = items,
            Matchups = matchups,
            ItemBuilds = heroes.ToDictionary(h => h.Id, _ => build),
            HeroAbilities = new()
            {
                ["npc_dota_hero_legion_commander"] =
                [
                    new("legion_commander_overwhelming_odds", "Overwhelming Odds", "Deals damage to enemies in an area.", false),
                    new("legion_commander_duel", "Duel", "Legion Commander and the target enemy hero are forced to attack each other for a short duration.", true),
                ],
                ["npc_dota_hero_lion"] =
                [
                    new("lion_impale", "Earth Spike", "Rock spikes stun enemies in a line.", false),
                    new("lion_finger_of_death", "Finger of Death", "Rips at an enemy unit, dealing heavy magic damage.", true),
                ],
                ["npc_dota_hero_riki"] =
                [
                    new("riki_smoke_screen", "Smoke Screen", "Silences enemies in an area.", false),
                    new("riki_tricks_of_the_trade", "Tricks of the Trade", "Riki phases out and strikes enemies around him.", true),
                ],
            },
        };
    }

    /// <summary>A GSI payload like Dota sends it, as JSON.</summary>
    public static string Gsi(string matchId = "8000000001", string phase = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", int clock = 900,
        string hero = "npc_dota_hero_legion_commander", int gold = 4200, string token = TestApp.Token, string team = "radiant",
        string items = """{"slot0":{"name":"item_magic_wand"},"slot1":{"name":"empty"}}""", string steamId = "76561198000000005") => $$$"""
        {
          "provider": {"name":"Dota 2","appid":570,"version":47,"timestamp":1765900000},
          "map": {"name":"start","matchid":"{{{matchId}}}","game_time":{{{clock + 90}}},"clock_time":{{{clock}}},"daytime":true,
                  "game_state":"{{{phase}}}","paused":false},
          "player": {"steamid":"{{{steamId}}}","name":"me","kills":3,"deaths":2,"assists":5,"last_hits":80,"denies":4,
                     "team_name":"{{{team}}}","gold":{{{gold}}},"gpm":450,"xpm":500},
          "hero": {"id":104,"name":"{{{hero}}}","level":11,"alive":true,"buyback_cost":1200,"health_percent":80,"mana_percent":60},
          "abilities": {"ability0":{"name":"legion_commander_overwhelming_odds","level":4,"ultimate":false},
                        "ability5":{"name":"legion_commander_duel","level":1,"ultimate":true}},
          "items": {{{items}}},
          "auth": {"token":"{{{token}}}"}
        }
        """;
}
