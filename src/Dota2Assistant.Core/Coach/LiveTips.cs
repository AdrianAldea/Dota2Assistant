using System.Globalization;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Coach;

/// <summary>What a tip is about. Also used to show an icon or label on the pages.</summary>
public enum TipKind
{
    RepeatedDeaths,
    Roshan,
    Detection,
    Buyback,
    PowerSpike,
    AffordItem,
    EnemyItem,
}

/// <summary>
/// A moment worth a tip, found by <see cref="LiveTipRules"/>.
/// </summary>
/// <param name="Key">Unique per moment, so the same tip is never given twice in a match (e.g. "level-6").</param>
/// <param name="Facts">What our code knows about the moment. The model turns these into one sentence.</param>
/// <param name="Fallback">Plain tip used when no model is available or it fails, so tips work without AI too.</param>
/// <param name="Priority">Higher wins when several moments come at once. 3 = urgent, 1 = nice to know.</param>
public sealed record TipTrigger(TipKind Kind, string Key, IReadOnlyList<string> Facts, string Fallback, int Priority);

/// <summary>A tip shown to the player.</summary>
/// <param name="ClockTime">In-game clock in seconds when it was given.</param>
/// <param name="FromModel">True when the AI wrote it, false when it is the plain fallback text.</param>
public sealed record LiveTip(DateTimeOffset At, int ClockTime, TipKind Kind, string Text, bool FromModel);

/// <summary>What the rules need besides the raw game state. Built by the caller from the draft and the item suggester.</summary>
/// <param name="Hero">Your hero's display name.</param>
/// <param name="Enemies">Enemy heroes and what they bring (invisible, magic damage...).</param>
/// <param name="Items">Item suggestions for right now, best first.</param>
/// <param name="ItemCost">Cost of an item by GSI name (item_blink), or null if unknown.</param>
/// <param name="EnemyItems">Enemy items the overlay saw on screen this match, or null when it saw none.</param>
public sealed record LiveContext(
    string Hero,
    IReadOnlyList<EnemyThreatInfo> Enemies,
    IReadOnlyList<ItemSuggestion> Items,
    Func<string, int?> ItemCost,
    IReadOnlyList<EnemyItemNews>? EnemyItems = null);

/// <summary>An enemy item seen on screen, with the items that answer it.</summary>
/// <param name="Answers">Display names of items that counter it (from <see cref="ItemRules"/>), best first.</param>
public sealed record EnemyItemNews(string Enemy, string Item, int Cost, int FirstSeenClock, IReadOnlyList<string> Threats, IReadOnlyList<string> Answers);

/// <summary>
/// Rule-based detection of moments that deserve a short tip during a match. Our code decides WHEN to speak and
/// collects the facts; the model only phrases them. Feed it every game state with <see cref="Observe"/>.
///
/// Dota only sends your own hero's data to players, so the rules cannot see who killed you, and see enemy items only
/// when the overlay has read them off the screen. They use your deaths, gold, level, items, the clock, the draft,
/// Roshan kills from GSI events, and those enemy items.
/// Not thread-safe: one instance per game, used by one background loop.
/// </summary>
public sealed class LiveTipRules
{
    // Deaths: this many deaths within the window means something is going wrong.
    public const int DeathsForTip = 3;
    public const int DeathWindowSeconds = 10 * 60;

    // Roshan respawns at a random moment 8 to 11 minutes after it dies.
    public const int RoshanMinRespawn = 8 * 60;
    public const int RoshanMaxRespawn = 11 * 60;

    // Detection reminders start after the laning stage and repeat at most this often.
    public const int DetectionFrom = 8 * 60;
    public const int DetectionEvery = 10 * 60;

    // Buyback reminders from this point of the game, at most this often.
    public const int BuybackFrom = 30 * 60;
    public const int BuybackEvery = 5 * 60;

    // Items worth a "power spike" tip when you finish them, and items worth an "you can buy it" tip.
    public const int PowerSpikeItemCost = 2500;
    public const int AffordItemMinCost = 1000;

    private static readonly int[] UltimateLevels = [6, 12, 18];
    private static readonly HashSet<string> DetectionItems = ["item_dust", "item_ward_sentry", "item_ward_dispenser", "item_gem"];

    private readonly HashSet<string> _fired = [];
    private readonly List<int> _deathTimes = [];
    private readonly HashSet<int> _roshanKills = [];
    private string? _matchId;
    private int? _lastDeaths;
    private int? _lastLevel;
    private HashSet<string>? _lastItems;

    /// <summary>Roshan kills seen this match, as clock times in seconds.</summary>
    public IReadOnlyCollection<int> RoshanKills => _roshanKills;

    /// <summary>
    /// Records the new state and returns the moments that deserve a tip now, best first.
    /// A returned moment is not used up until <see cref="MarkGiven"/> is called, so a tip that was held back
    /// (for example because another tip was given a moment ago) can come back on a later call while it still applies.
    /// </summary>
    public IReadOnlyList<TipTrigger> Observe(GameState state, LiveContext context)
    {
        var clock = state.Map?.ClockTime ?? 0;
        ResetOnNewMatch(state.Map?.Matchid);

        var triggers = new List<TipTrigger>();
        Deaths(state, context, clock, triggers);
        Roshan(state, clock, triggers);
        Detection(state, context, clock, triggers);
        Buyback(state, clock, triggers);
        PowerSpikes(state, context, triggers);
        Afford(state, context, triggers);
        EnemyItems(context, clock, triggers);

        return triggers
            .Where(t => !_fired.Contains(t.Key))
            .OrderByDescending(t => t.Priority)
            .ToList();
    }

    /// <summary>Marks a moment as used, so it is not suggested again this match.</summary>
    public void MarkGiven(TipTrigger trigger) => _fired.Add(trigger.Key);

    private void ResetOnNewMatch(string? matchId)
    {
        if (string.IsNullOrEmpty(matchId) || matchId == "0" || matchId == _matchId) return;
        _matchId = matchId;
        _fired.Clear();
        _deathTimes.Clear();
        _roshanKills.Clear();
        _lastDeaths = null;
        _lastLevel = null;
        _lastItems = null;
    }

    // "You died 3 times in the last 10 minutes": names the enemies that bring disables or burst, and counter items.
    private void Deaths(GameState state, LiveContext context, int clock, List<TipTrigger> triggers)
    {
        var deaths = state.Player?.Deaths;
        if (deaths is null) return;

        // The first state only sets the starting point, so a restart of the assistant mid-game doesn't count old deaths.
        if (_lastDeaths is { } last && deaths > last)
            for (var i = last; i < deaths; i++) _deathTimes.Add(clock);
        _lastDeaths = deaths;

        var recent = _deathTimes.Count(t => clock - t <= DeathWindowSeconds);
        if (recent < DeathsForTip) return;

        var minutes = Math.Max(1, (clock - _deathTimes[^recent]) / 60 + 1);
        var dangerous = context.Enemies
            .Where(e => e.Threats.Any(t => t is "disables" or "magic damage" or "physical burst" or "invisible" or "silences"))
            .Select(e => $"{e.Enemy} ({string.Join(", ", e.Threats)})")
            .ToList();
        var counters = context.Items.Where(i => i.Reasons.Any(r => r.StartsWith("vs ", StringComparison.Ordinal))).Take(3).ToList();

        var facts = new List<string> { $"I am playing {context.Hero} and died {recent} times in the last {minutes} minutes (total deaths: {deaths})." };
        if (dangerous.Count > 0) facts.Add("Enemy heroes that can kill me quickly: " + string.Join("; ", dangerous) + ".");
        if (counters.Count > 0) facts.Add("Items that answer them: " + string.Join("; ", counters.Select(i => $"{i.Name} ({i.Reasons[0]})")) + ".");
        facts.Add("Dota does not tell us who killed me, so do not claim to know.");

        var fallback = counters.Count > 0
            ? $"{recent} deaths in {minutes} min. Play safer and get {counters[0].Name}."
            : $"{recent} deaths in {minutes} min. Play safer: stay near your team and keep vision.";
        // Keyed by total deaths, so a 4th death in the window can give a new tip later.
        triggers.Add(new TipTrigger(TipKind.RepeatedDeaths, $"deaths-{deaths}", facts, fallback, 3));
    }

    // "Roshan can be up from 28:10": from roshan_killed events, which come only when events are on in the cfg file.
    private void Roshan(GameState state, int clock, List<TipTrigger> triggers)
    {
        // Event times are game time; the clock starts later (at the horn), so convert with the current difference.
        var offset = (state.Map?.GameTime ?? 0) - clock;
        foreach (var e in state.Events ?? [])
            if (e.EventType == "roshan_killed" && e.GameTime is { } t)
                _roshanKills.Add(t - offset);

        if (_roshanKills.Count == 0) return;
        var killedAt = _roshanKills.Max();
        var from = killedAt + RoshanMinRespawn;
        var to = killedAt + RoshanMaxRespawn;

        // Remind a minute before the earliest respawn, while it is still useful.
        if (clock < from - 60 || clock > to) return;
        var facts = new List<string>
        {
            $"Roshan was killed at {Clock(killedAt)}. It respawns at a random time between {Clock(from)} and {Clock(to)}. The game clock is {Clock(clock)}.",
            "Remind me to prepare: vision near the Roshan pit, and grouping with the team.",
        };
        triggers.Add(new TipTrigger(TipKind.Roshan, $"roshan-{killedAt}", facts,
            $"Roshan can respawn between {Clock(from)} and {Clock(to)}. Get vision on the pit and group up.", 3));
    }

    // "Riki is invisible and you have no detection": repeats every 10 minutes while true.
    private void Detection(GameState state, LiveContext context, int clock, List<TipTrigger> triggers)
    {
        if (clock < DetectionFrom) return;
        var invisible = context.Enemies.Where(e => e.Threats.Contains("invisible")).Select(e => e.Enemy).ToList();
        if (invisible.Count == 0) return;
        if (OwnedItems(state).Any(DetectionItems.Contains)) return;

        var names = string.Join(", ", invisible);
        var facts = new List<string>
        {
            $"Enemy heroes that go invisible: {names}.",
            "I carry no Dust of Appearance, Sentry Ward or Gem. Detection is cheap and team-wide useful.",
        };
        triggers.Add(new TipTrigger(TipKind.Detection, $"detection-{clock / DetectionEvery}", facts,
            $"{names} can go invisible and you have no detection. Carry Dust or a Sentry.", 2));
    }

    // "Keep 2,100 gold for buyback": late game, when your gold is below the buyback cost.
    private static void Buyback(GameState state, int clock, List<TipTrigger> triggers)
    {
        if (clock < BuybackFrom) return;
        if (state.Hero?.BuybackCost is not { } cost || state.Player?.Gold is not { } gold || gold >= cost) return;

        var facts = new List<string>
        {
            $"The game clock is {Clock(clock)}. Buyback costs {cost} gold and I have {gold}.",
            "Late in the game a death without buyback can lose the game.",
        };
        triggers.Add(new TipTrigger(TipKind.Buyback, $"buyback-{clock / BuybackEvery}", facts,
            $"Keep {cost} gold for buyback before you spend it all.", 2));
    }

    // "Level 6, look for a fight" and "Black King Bar done": moments when you are suddenly stronger.
    private void PowerSpikes(GameState state, LiveContext context, List<TipTrigger> triggers)
    {
        var level = state.Hero?.Level;
        if (level is { } lv && _lastLevel is { } before)
            foreach (var ult in UltimateLevels.Where(u => before < u && lv >= u))
                triggers.Add(new TipTrigger(TipKind.PowerSpike, $"level-{ult}",
                    [$"I am playing {context.Hero} and just reached level {ult}, so my ultimate got stronger or is now available.",
                     "Say how to use this power spike, in general terms for my hero."],
                    $"Level {ult}: your ultimate is stronger. Look for a fight with your team.", 1));
        if (level is not null) _lastLevel = level;

        var items = OwnedItems(state).ToHashSet();
        if (_lastItems is not null)
            foreach (var item in items.Except(_lastItems))
                if (context.ItemCost(item) is { } cost && cost >= PowerSpikeItemCost)
                {
                    var name = context.Items.FirstOrDefault(i => "item_" + i.Key == item)?.Name ?? Pretty(item);
                    triggers.Add(new TipTrigger(TipKind.PowerSpike, $"item-{item}",
                        [$"I am playing {context.Hero} and just finished {name} ({cost} gold).",
                         "Say how this item changes what I should do now, in general terms."],
                        $"{name} done: this is a power spike. Use it to take fights or objectives.", 1));
                }
        _lastItems = items;
    }

    // "You have 4,300 gold: buy Black King Bar": the best suggestion is affordable and worth it.
    private static void Afford(GameState state, LiveContext context, List<TipTrigger> triggers)
    {
        if (state.Hero?.Alive == false) return;
        var top = context.Items.FirstOrDefault();
        if (top is null || !top.CanAfford || top.Cost < AffordItemMinCost) return;

        var facts = new List<string>
        {
            $"I have {state.Player?.Gold} gold. The top item suggestion is {top.Name}, which I can afford now ({top.RemainingCost} gold left to pay).",
            $"Why it is suggested: {string.Join("; ", top.Reasons)}.",
        };
        triggers.Add(new TipTrigger(TipKind.AffordItem, $"afford-{top.Key}", facts,
            $"You can buy {top.Name} now.", 1));
    }

    // Enemy items worth a tip: big items (2,500 gold or more) and items that change what you should buy.
    // Only for items seen in the last 2 minutes, so a tip never comes long after the fact.
    public const int EnemyItemRecentSeconds = 120;

    // "SF has Blink Dagger: consider Orchid": seen on screen by the overlay.
    private static void EnemyItems(LiveContext context, int clock, List<TipTrigger> triggers)
    {
        foreach (var news in context.EnemyItems ?? [])
        {
            if (clock - news.FirstSeenClock > EnemyItemRecentSeconds) continue;
            if (news.Cost < PowerSpikeItemCost && news.Answers.Count == 0) continue;

            var facts = new List<string> { $"The enemy {news.Enemy} has {news.Item} ({news.Cost} gold), first seen at {Clock(news.FirstSeenClock)}." };
            if (news.Threats.Count > 0) facts.Add($"It gives them: {string.Join(", ", news.Threats)}.");
            if (news.Answers.Count > 0) facts.Add($"Items that answer it: {string.Join(", ", news.Answers)}.");
            facts.Add($"I am playing {context.Hero}. Say what changes for me.");

            var fallback = news.Answers.Count > 0
                ? $"{news.Enemy} has {news.Item}. Consider {news.Answers[0]}."
                : $"{news.Enemy} has {news.Item}: be careful in fights.";
            triggers.Add(new TipTrigger(TipKind.EnemyItem, $"enemy-item-{news.Enemy}-{news.Item}", facts, fallback, 2));
        }
    }

    private static IEnumerable<string> OwnedItems(GameState state) =>
        state.Items?.Values.Where(i => !i.IsEmpty).Select(i => i.Name!) ?? [];

    /// <summary>"item_black_king_bar" → "Black King Bar", for items the suggester didn't name.</summary>
    private static string Pretty(string gsiName) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(gsiName.Replace("item_", "").Replace('_', ' '));

    /// <summary>Seconds → "28:10".</summary>
    public static string Clock(int seconds) =>
        (seconds < 0 ? "-" : "") + $"{Math.Abs(seconds) / 60}:{Math.Abs(seconds) % 60:00}";
}
