namespace Dota2Assistant.Core.State;

/// <summary>A meaningful change between two consecutive GSI updates.</summary>
public abstract record GameEvent
{
    public abstract string Describe();
}

public sealed record MatchPhaseChanged(string? From, string To) : GameEvent
{
    public override string Describe() => $"Match phase: {From ?? "none"} -> {To}";
}

/// <summary>Dota sent a match id different from the last one: a new match has begun.</summary>
public sealed record NewMatchStarted(string MatchId) : GameEvent
{
    public override string Describe() => $"New match: {MatchId}";
}

public sealed record HeroPicked(string HeroName) : GameEvent
{
    public override string Describe() => $"Hero picked: {HeroName}";
}

public sealed record HeroLeveledUp(int Level) : GameEvent
{
    public override string Describe() => $"Hero reached level {Level}";
}

public sealed record ItemAcquired(string Slot, string ItemName) : GameEvent
{
    public override string Describe() => $"Item acquired: {ItemName} ({Slot})";
}

public sealed record ItemLost(string Slot, string ItemName) : GameEvent
{
    public override string Describe() => $"Item gone: {ItemName} ({Slot})";
}
