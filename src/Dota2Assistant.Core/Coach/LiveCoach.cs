using Dota2Assistant.Core.Gsi;

namespace Dota2Assistant.Core.Coach;

/// <summary>The tips given in the current match, newest last. Thread-safe; register as a singleton.</summary>
public sealed class LiveTipFeed
{
    private const int MaxTips = 30;
    private readonly Lock _lock = new();
    private readonly List<LiveTip> _tips = [];

    public IReadOnlyList<LiveTip> All { get { lock (_lock) return [.. _tips]; } }

    public void Add(LiveTip tip)
    {
        lock (_lock)
        {
            _tips.Add(tip);
            if (_tips.Count > MaxTips) _tips.RemoveAt(0);
        }
    }

    /// <summary>Called when a new match starts, so old tips don't show up in it.</summary>
    public void Clear() { lock (_lock) _tips.Clear(); }
}

/// <summary>
/// Decides when to give a live tip and gets it written. Each game state goes through <see cref="LiveTipRules"/>;
/// the best moment is passed to the model for one sentence, at most one tip per <see cref="CoachOptions.TipIntervalSeconds"/>.
/// When the model is not available, the rule's plain text is used instead, so tips still work.
/// </summary>
public sealed class LiveCoach(ICoachLlm llm, CoachOptions options, LiveTipFeed feed, TimeProvider clock)
{
    // How long one tip may take to write. A tip that comes later is no longer about "now".
    private static readonly TimeSpan ModelTimeout = TimeSpan.FromSeconds(20);

    private readonly LiveTipRules _rules = new();
    private DateTimeOffset? _lastTipAt;
    private string? _matchId;

    // A copy for other threads: the rules' own set changes while the loop runs, and reading it from a request
    // at the moment Roshan dies would throw "collection was modified".
    private volatile int[] _roshanKills = [];

    /// <summary>Roshan kills seen this match, as clock times. Safe to read from any thread.</summary>
    public IReadOnlyCollection<int> RoshanKills => _roshanKills;

    /// <summary>
    /// Looks at the new game state and gives at most one tip. Returns the tip, or null when there is nothing to say
    /// or the last tip was too recent. Call it from one loop only.
    /// </summary>
    public async Task<LiveTip?> StepAsync(GameState state, LiveContext context, CancellationToken ct)
    {
        var triggers = Watch(state, context);
        if (triggers.Count == 0) return null;

        // Urgent tips (deaths, Roshan) may come sooner than the normal interval, but never right after another tip.
        var best = triggers[0];
        var now = clock.GetUtcNow();
        var interval = TimeSpan.FromSeconds(Math.Max(10, options.TipIntervalSeconds));
        var wait = best.Priority >= 3 ? interval / 3 : interval;
        if (_lastTipAt is { } last && now - last < wait) return null;

        _rules.MarkGiven(best);
        _lastTipAt = now;

        var clockTime = state.Map?.ClockTime ?? 0;
        var (text, fromModel) = await WriteAsync(best, clockTime, ct);
        var tip = new LiveTip(now, clockTime, best.Kind, text, fromModel);
        feed.Add(tip);
        return tip;
    }

    /// <summary>
    /// Follows the match without giving a tip, for while live tips are turned off: Roshan kills stay known for
    /// questions, and deaths keep their own times, so turning tips on again doesn't report old deaths as new.
    /// Returns the moments that deserve a tip. Call it from the same loop as <see cref="StepAsync"/>.
    /// </summary>
    public IReadOnlyList<TipTrigger> Watch(GameState state, LiveContext context)
    {
        // A new match: forget the last match's tips and timer.
        var matchId = state.Map?.Matchid;
        if (!string.IsNullOrEmpty(matchId) && matchId != "0" && matchId != _matchId)
        {
            if (_matchId is not null) feed.Clear();
            _matchId = matchId;
            _lastTipAt = null;
        }

        var triggers = _rules.Observe(state, context);
        _roshanKills = [.. _rules.RoshanKills];
        return triggers;
    }

    /// <summary>Asks the model for one sentence, or falls back to the rule's own text.</summary>
    private async Task<(string Text, bool FromModel)> WriteAsync(TipTrigger trigger, int clock, CancellationToken ct)
    {
        if (!llm.IsConfigured) return (trigger.Fallback, false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ModelTimeout);
        try
        {
            var text = await llm.AskAsync(CoachPrompts.LiveSystem, CoachPrompts.ForLiveTip(trigger, clock, feed.All), timeout.Token);
            // Models sometimes wrap the sentence in quotes or add a second line; keep the first line only.
            var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()?.Trim('"', ' ');
            // Laning advice late in the game is the model's generic fallback, not a tip about this moment.
            return string.IsNullOrEmpty(line) || !LiveTipRules.FitsPhase(line, clock) ? (trigger.Fallback, false) : (line, true);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Any failure (not running, timeout, odd answer) falls back to the rule's own text: a tip must never be lost.
            return (trigger.Fallback, false);
        }
    }
}
