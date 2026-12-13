namespace Dota2Assistant.Core.Draft;

/// <summary>The draft as entered on the draft page, kept on the server so in-game features can use the enemy heroes.</summary>
public sealed record DraftState
{
    public List<string> Enemies { get; init; } = [];
    public List<string> Allies { get; init; } = [];
    public List<string> Banned { get; init; } = [];

    /// <summary>"page" when entered by hand, "detected" when filled in by automatic detection.</summary>
    public string Source { get; init; } = "page";

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Thread-safe holder for the current <see cref="DraftState"/>. Register as a singleton.</summary>
public sealed class CurrentDraft
{
    private volatile DraftState _state = new();

    public DraftState State => _state;

    public void Set(DraftState state) => _state = state with
    {
        Enemies = [.. state.Enemies.Take(5)],
        Allies = [.. state.Allies.Take(4)],
        Banned = [.. state.Banned.Take(24)],
        UpdatedAt = DateTimeOffset.UtcNow,
    };
}
