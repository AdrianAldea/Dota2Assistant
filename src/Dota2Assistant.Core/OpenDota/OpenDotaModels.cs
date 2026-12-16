namespace Dota2Assistant.Core.OpenDota;

// Raw response shapes from https://api.opendota.com/api (snake_case JSON).
// Only the fields we use are mapped.

/// <summary>/heroStats: one entry per hero, with pick/win counts.</summary>
public sealed record OdHeroStats
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string LocalizedName { get; init; } = "";
    public string? PrimaryAttr { get; init; }
    public string? AttackType { get; init; }
    public string[] Roles { get; init; } = [];
    public string? Icon { get; init; }
    public long PubPick { get; init; }
    public long PubWin { get; init; }
    public long ProPick { get; init; }
    public long ProWin { get; init; }
    public long ProBan { get; init; }
}

/// <summary>/heroes/{id}/matchups: how the hero did against each other hero.</summary>
public sealed record OdMatchup
{
    public int HeroId { get; init; }
    public int GamesPlayed { get; init; }
    public int Wins { get; init; }
}

/// <summary>/heroes/{id}/itemPopularity: item id (as string) → times bought, per game stage.</summary>
public sealed record OdItemPopularity
{
    public Dictionary<string, int> StartGameItems { get; init; } = [];
    public Dictionary<string, int> EarlyGameItems { get; init; } = [];
    public Dictionary<string, int> MidGameItems { get; init; } = [];
    public Dictionary<string, int> LateGameItems { get; init; } = [];
}

/// <summary>/constants/items: keyed by item key without the "item_" prefix, e.g. "blink".</summary>
public sealed record OdItem
{
    public int Id { get; init; }
    public string? Dname { get; init; }
    public int? Cost { get; init; }
    public string? Qual { get; init; }
    public string[]? Components { get; init; }
}

/// <summary>/matches/{id}: one match. Detailed fields (lh_t, purchase_log, killed_by...) are only filled once OpenDota has parsed the replay.</summary>
public sealed record OdMatch
{
    public long MatchId { get; init; }

    /// <summary>Length in seconds.</summary>
    public int Duration { get; init; }

    public bool RadiantWin { get; init; }

    /// <summary>Unix time in seconds.</summary>
    public long StartTime { get; init; }

    /// <summary>Set when the replay was parsed. Null = only basic stats are available.</summary>
    public int? Version { get; init; }

    public List<OdMatchPlayer> Players { get; init; } = [];

    public bool IsParsed => Version is not null;
}

/// <summary>One player of a match.</summary>
public sealed record OdMatchPlayer
{
    /// <summary>32-bit Steam account id. Null when the player hides their match data.</summary>
    public long? AccountId { get; init; }

    public int HeroId { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("isRadiant")]
    public bool IsRadiant { get; init; }

    public int Kills { get; init; }
    public int Deaths { get; init; }
    public int Assists { get; init; }
    public int LastHits { get; init; }
    public int Denies { get; init; }
    public int GoldPerMin { get; init; }
    public int XpPerMin { get; init; }
    public int Level { get; init; }
    public int NetWorth { get; init; }
    public int HeroDamage { get; init; }
    public int TowerDamage { get; init; }
    public int HeroHealing { get; init; }

    /// <summary>1 safe lane, 2 mid, 3 off lane, 4 jungle. Parsed matches only.</summary>
    public int? LaneRole { get; init; }

    /// <summary>Last hits at the end of each minute. Parsed matches only.</summary>
    public List<int>? LhT { get; init; }

    /// <summary>Items bought, with the time in seconds. Parsed matches only.</summary>
    public List<OdPurchase>? PurchaseLog { get; init; }

    /// <summary>Who killed this player and how often, e.g. npc_dota_hero_lion → 3. Parsed matches only.</summary>
    public Dictionary<string, int>? KilledBy { get; init; }

    public int? ObsPlaced { get; init; }
    public int? SenPlaced { get; init; }
    public int? CampsStacked { get; init; }
    public int? BuybackCount { get; init; }

    /// <summary>Seconds spent dead. Parsed matches only.</summary>
    public int? LifeStateDead { get; init; }

    /// <summary>How this player did compared to others on the same hero: gold_per_min → { raw, pct }.</summary>
    public Dictionary<string, OdBenchmark>? Benchmarks { get; init; }
}

public sealed record OdPurchase(int Time, string Key);

/// <summary>pct = share of players on this hero who did worse (0.8 = better than 80%).</summary>
public sealed record OdBenchmark(double? Raw, double? Pct);

/// <summary>/players/{account_id}/heroes: how one player did on each hero.</summary>
public sealed record OdPlayerHero
{
    public int HeroId { get; init; }

    /// <summary>Unix time in seconds of the last game on this hero.</summary>
    public long LastPlayed { get; init; }

    public int Games { get; init; }
    public int Win { get; init; }
}

/// <summary>/constants/hero_abilities: the abilities of one hero, by internal name ("antimage_blink").</summary>
public sealed record OdHeroAbilities
{
    public List<string> Abilities { get; init; } = [];
}

/// <summary>/constants/abilities: keyed by ability name (legion_commander_duel). Only the text we show the coach.</summary>
public sealed record OdAbility
{
    public string? Dname { get; init; }
    public string? Desc { get; init; }
}
