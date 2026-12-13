namespace Dota2Assistant.Core.Data;

// Our own model of the reference data, built from OpenDota and cached to disk.

public sealed record DotaData
{
    public DateTimeOffset FetchedAt { get; init; }
    public List<Hero> Heroes { get; init; } = [];
    public List<Item> Items { get; init; } = [];

    /// <summary>Hero id → how that hero did against each enemy hero.</summary>
    public Dictionary<int, List<Matchup>> Matchups { get; init; } = [];

    /// <summary>Hero id → most bought items per game stage.</summary>
    public Dictionary<int, ItemBuild> ItemBuilds { get; init; } = [];

    public static readonly DotaData Empty = new();
}

public sealed record Hero
{
    public int Id { get; init; }

    /// <summary>Internal name, same as GSI sends: npc_dota_hero_axe.</summary>
    public string Name { get; init; } = "";

    public string LocalizedName { get; init; } = "";
    public string? PrimaryAttr { get; init; }
    public string? AttackType { get; init; }
    public string[] Roles { get; init; } = [];
    public long PubPicks { get; init; }
    public long PubWins { get; init; }
    public long ProPicks { get; init; }
    public long ProWins { get; init; }
    public long ProBans { get; init; }

    public double PubWinRate => PubPicks == 0 ? 0 : (double)PubWins / PubPicks;
}

public sealed record Item
{
    public int Id { get; init; }

    /// <summary>Key without prefix, e.g. "blink".</summary>
    public string Key { get; init; } = "";

    public string DisplayName { get; init; } = "";
    public int Cost { get; init; }
    public string[] Components { get; init; } = [];

    /// <summary>Name as GSI sends it, e.g. "item_blink".</summary>
    public string GsiName => "item_" + Key;
}

/// <summary>How a hero did against <see cref="EnemyHeroId"/>.</summary>
public sealed record Matchup(int EnemyHeroId, int Games, int Wins)
{
    public double WinRate => Games == 0 ? 0 : (double)Wins / Games;
}

public sealed record ItemCount(int ItemId, int Count);

public sealed record ItemBuild
{
    public List<ItemCount> Start { get; init; } = [];
    public List<ItemCount> Early { get; init; } = [];
    public List<ItemCount> Mid { get; init; } = [];
    public List<ItemCount> Late { get; init; } = [];
}
