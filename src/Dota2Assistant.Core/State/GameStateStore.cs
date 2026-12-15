using Dota2Assistant.Core.Gsi;

namespace Dota2Assistant.Core.State;

/// <summary>Holds the latest game state received from Dota 2. Thread-safe; register as a singleton.</summary>
public sealed class GameStateStore
{
    private readonly Lock _lock = new();
    private GameState? _current;
    private string? _rawJson;
    private DateTimeOffset? _receivedAt;
    // The map section (and its match id) is missing in menus, so remember the last match seen.
    private string? _lastMatchId;

    public GameState? Current { get { lock (_lock) return _current; } }
    public string? RawJson { get { lock (_lock) return _rawJson; } }
    public DateTimeOffset? ReceivedAt { get { lock (_lock) return _receivedAt; } }

    /// <summary>Stores the new state and returns what changed since the previous one.</summary>
    public IReadOnlyList<GameEvent> Update(GameState state, string rawJson, DateTimeOffset receivedAt)
    {
        lock (_lock)
        {
            var events = GameStateDiff.Compare(_current, state).ToList();

            var matchId = state.Map?.Matchid;
            if (!string.IsNullOrEmpty(matchId) && matchId != "0" && matchId != _lastMatchId)
            {
                // Only after an earlier match: right after the assistant starts, the draft may be for this match.
                if (_lastMatchId is not null)
                    events.Insert(0, new NewMatchStarted(matchId));
                _lastMatchId = matchId;
            }

            _current = state;
            _rawJson = rawJson;
            _receivedAt = receivedAt;
            return events;
        }
    }
}
