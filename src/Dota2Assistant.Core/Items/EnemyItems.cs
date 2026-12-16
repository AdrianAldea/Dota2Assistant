using Dota2Assistant.Core.Detection;

namespace Dota2Assistant.Core.Items;

/// <summary>An item seen in an enemy's inventory, and the game clock when it was first seen.</summary>
public sealed record SeenEnemyItem(int HeroId, string ItemKey, int FirstSeenClock);

/// <summary>An enemy item for the item suggester: the enemy's name (any form) and the item key ("blink").</summary>
public sealed record EnemyItem(string Enemy, string ItemKey);

/// <summary>
/// What enemy items mean for you: the same threats as the hero list in <see cref="EnemyThreats"/>, so the same
/// answers (<see cref="ItemRules"/>) apply. "SF bought Blink Dagger" = more escapes and jumps → Orchid, Hex...
/// Keys are OpenDota item keys. Not exhaustive: items not listed add no threats.
/// </summary>
public static class EnemyItemThreats
{
    public static readonly IReadOnlyDictionary<string, Threat[]> ByItem = new Dictionary<string, Threat[]>
    {
        ["blink"] = [Threat.Mobility],
        ["overwhelming_blink"] = [Threat.Mobility],
        ["swift_blink"] = [Threat.Mobility, Threat.PhysicalBurst],
        ["arcane_blink"] = [Threat.Mobility, Threat.MagicBurst],
        ["force_staff"] = [Threat.Mobility],
        ["hurricane_pike"] = [Threat.Mobility],
        ["cyclone"] = [Threat.Buffs],
        ["wind_waker"] = [Threat.Mobility, Threat.Buffs],
        ["invis_sword"] = [Threat.Invisible],
        ["silver_edge"] = [Threat.Invisible, Threat.PhysicalBurst],
        ["glimmer_cape"] = [Threat.Invisible, Threat.Buffs],
        ["ghost"] = [Threat.Buffs],
        ["ethereal_blade"] = [Threat.MagicBurst, Threat.Buffs],
        ["aeon_disk"] = [Threat.Buffs],
        ["sphere"] = [Threat.Buffs],
        ["butterfly"] = [Threat.Evasion, Threat.PhysicalBurst],
        ["heavens_halberd"] = [Threat.Evasion, Threat.Disables],
        ["manta"] = [Threat.Illusions],
        ["satanic"] = [Threat.Healing, Threat.Buffs],
        ["heart"] = [Threat.Healing],
        ["mekansm"] = [Threat.Healing],
        ["guardian_greaves"] = [Threat.Healing],
        ["holy_locket"] = [Threat.Healing],
        ["daedalus"] = [Threat.PhysicalBurst],
        ["desolator"] = [Threat.PhysicalBurst],
        ["monkey_king_bar"] = [Threat.PhysicalBurst],
        ["bfury"] = [Threat.PhysicalBurst],
        ["dagon"] = [Threat.MagicBurst], // all levels: dagon_2 to dagon_5 are matched by For()
        ["kaya_and_sange"] = [Threat.MagicBurst],
        ["orchid"] = [Threat.Silences],
        ["bloodthorn"] = [Threat.Silences, Threat.PhysicalBurst],
        ["sheepstick"] = [Threat.Disables],
        ["abyssal_blade"] = [Threat.Disables],
        ["rod_of_atos"] = [Threat.Disables],
        ["gungir"] = [Threat.Disables],
        ["black_king_bar"] = [Threat.Buffs],
        ["mask_of_madness"] = [Threat.Buffs],
        ["radiance"] = [Threat.MagicBurst],
    };

    public static IReadOnlyList<Threat> For(string itemKey)
    {
        var key = itemKey.Replace("item_", "");
        if (key.StartsWith("dagon", StringComparison.Ordinal)) key = "dagon";
        return ByItem.GetValueOrDefault(key) ?? [];
    }
}

/// <summary>
/// Enemy items seen on screen in this match, kept until the next match starts. Items are only added: Dota shows an
/// inventory only while you have that enemy selected, so an item not seen again may simply not have been looked at.
/// </summary>
public sealed class EnemyItemLog
{
    readonly Lock _lock = new();
    readonly Dictionary<(int Hero, string Item), SeenEnemyItem> _seen = [];
    string? _matchId;

    public IReadOnlyList<SeenEnemyItem> All
    {
        get { lock (_lock) return [.. _seen.Values.OrderBy(s => s.FirstSeenClock)]; }
    }

    /// <summary>All seen items, in the form the item suggester takes.</summary>
    public List<EnemyItem> ForSuggester() => [.. All.Select(s => new EnemyItem(s.HeroId.ToString(), s.ItemKey))];

    /// <summary>One line per enemy for the coach: "Shadow Fiend: Blink Dagger (14:00), Black King Bar (21:30)".</summary>
    public List<string> Describe(Func<int, string?> heroName, Func<string, string?> itemName) =>
    [
        .. All.GroupBy(s => s.HeroId).Select(g => $"{heroName(g.Key) ?? $"hero {g.Key}"}: " +
            string.Join(", ", g.Select(s => $"{itemName(s.ItemKey) ?? s.ItemKey} ({Coach.LiveTipRules.Clock(s.FirstSeenClock)})"))),
    ];

    /// <summary>Items of one enemy, first seen first.</summary>
    public IReadOnlyList<SeenEnemyItem> Of(int heroId) => [.. All.Where(s => s.HeroId == heroId)];

    /// <summary>Adds what the overlay saw and returns the items not seen before.</summary>
    /// <param name="matchId">From Dota (GSI). A new match id clears the items of the last match.</param>
    public IReadOnlyList<SeenEnemyItem> Record(string? matchId, EnemyItemReading reading, int clock)
    {
        lock (_lock)
        {
            if (matchId != _matchId)
            {
                _seen.Clear();
                _matchId = matchId;
            }

            var added = new List<SeenEnemyItem>();
            foreach (var key in reading.Items.Select(k => k.Replace("item_", "")).Distinct())
                if (_seen.TryAdd((reading.HeroId, key), new SeenEnemyItem(reading.HeroId, key, clock)))
                    added.Add(_seen[(reading.HeroId, key)]);
            return added;
        }
    }

    public void Clear()
    {
        lock (_lock) { _seen.Clear(); _matchId = null; }
    }
}
