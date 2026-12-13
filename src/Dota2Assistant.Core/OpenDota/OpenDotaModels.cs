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
