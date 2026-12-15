namespace Dota2Assistant.Core.Gsi;

// Models for the JSON that Dota 2 Game State Integration (GSI) posts to our endpoint.
// Every property is nullable: which sections are sent depends on the cfg file and on
// where the player is (main menu, hero selection, in game, spectating).
// Property names map from snake_case via GsiJson.Options.

public sealed record GameState
{
    public Provider? Provider { get; init; }
    public MapState? Map { get; init; }
    public PlayerState? Player { get; init; }
    public HeroState? Hero { get; init; }
    public Dictionary<string, AbilityState>? Abilities { get; init; }

    /// <summary>Keys: slot0-slot8, stash0-stash5, teleport0, neutral0. Empty slots have name "empty".</summary>
    public Dictionary<string, ItemState>? Items { get; init; }

    public AuthState? Auth { get; init; }

    /// <summary>Recent game events such as Roshan kills. Only sent when "events" is on in the cfg file.</summary>
    public List<GsiEvent>? Events { get; init; }
}

/// <summary>One entry of the GSI "events" list, e.g. event_type "roshan_killed".</summary>
public sealed record GsiEvent
{
    /// <summary>Game time in seconds when it happened (includes the time before the horn, unlike clock_time).</summary>
    public int? GameTime { get; init; }

    /// <summary>roshan_killed, aegis_picked_up, bounty_rune_pickup, courier_killed, tip...</summary>
    public string? EventType { get; init; }

    public string? Team { get; init; }
}

public sealed record Provider
{
    public string? Name { get; init; }
    public int? Appid { get; init; }
    public int? Version { get; init; }
    public long? Timestamp { get; init; }
}

public sealed record MapState
{
    public string? Name { get; init; }
    public string? Matchid { get; init; }
    public int? GameTime { get; init; }
    public int? ClockTime { get; init; }
    public bool? Daytime { get; init; }
    public bool? NightstalkerNight { get; init; }

    /// <summary>e.g. DOTA_GAMERULES_STATE_HERO_SELECTION, DOTA_GAMERULES_STATE_GAME_IN_PROGRESS.</summary>
    public string? GameState { get; init; }

    public bool? Paused { get; init; }
    public string? WinTeam { get; init; }
}

public sealed record PlayerState
{
    public string? Steamid { get; init; }
    public string? Name { get; init; }
    public string? Activity { get; init; }
    public int? Kills { get; init; }
    public int? Deaths { get; init; }
    public int? Assists { get; init; }
    public int? LastHits { get; init; }
    public int? Denies { get; init; }
    public string? TeamName { get; init; }
    public int? Gold { get; init; }
    public int? GoldReliable { get; init; }
    public int? GoldUnreliable { get; init; }
    public int? Gpm { get; init; }
    public int? Xpm { get; init; }
}

public sealed record HeroState
{
    public int? Id { get; init; }

    /// <summary>Internal name, e.g. npc_dota_hero_axe. Empty until a hero is picked.</summary>
    public string? Name { get; init; }

    public int? Level { get; init; }
    public bool? Alive { get; init; }
    public int? RespawnSeconds { get; init; }
    public int? BuybackCost { get; init; }
    public int? Health { get; init; }
    public int? MaxHealth { get; init; }
    public int? HealthPercent { get; init; }
    public int? Mana { get; init; }
    public int? MaxMana { get; init; }
    public int? ManaPercent { get; init; }
    public bool? Silenced { get; init; }
    public bool? Stunned { get; init; }
    public bool? Disarmed { get; init; }
    public bool? Hexed { get; init; }
    public bool? AghanimsScepter { get; init; }
    public bool? AghanimsShard { get; init; }
}

public sealed record AbilityState
{
    public string? Name { get; init; }
    public int? Level { get; init; }
    public bool? CanCast { get; init; }
    public bool? Passive { get; init; }
    public bool? AbilityActive { get; init; }
    public int? Cooldown { get; init; }
    public bool? Ultimate { get; init; }
}

public sealed record ItemState
{
    public const string EmptyName = "empty";

    public string? Name { get; init; }
    public int? Purchaser { get; init; }
    public bool? CanCast { get; init; }
    public int? Cooldown { get; init; }
    public bool? Passive { get; init; }
    public int? Charges { get; init; }

    public bool IsEmpty => string.IsNullOrEmpty(Name) || Name == EmptyName;
}

public sealed record AuthState
{
    public string? Token { get; init; }
}
