using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Coach;

/// <summary>
/// Turns the live game into facts for a question asked during the match ("what should I buy next?").
/// Uses only what Dota sends to players: your hero, level, gold, items, K/D/A and the clock, plus the draft,
/// the item suggestions, Roshan kills and the tips already given.
/// </summary>
public static class GameQuestion
{
    /// <param name="state">The latest game state, or null when Dota isn't running.</param>
    /// <param name="items">Current item suggestions (with enemy threats), or null.</param>
    /// <param name="allies">Teammates' display names from the draft.</param>
    /// <param name="roshanKills">Roshan kills this match, as clock times.</param>
    /// <param name="recentTips">Tips given this match, newest last.</param>
    /// <param name="itemName">Display name of a GSI item (item_blink → Blink Dagger).</param>
    /// <param name="enemyItems">Enemy items the overlay saw on screen, one line per enemy, e.g. "Shadow Fiend: Blink Dagger (14:00)".</param>
    public static List<string> Facts(
        GameState? state,
        ItemSuggestions? items,
        IReadOnlyList<string> allies,
        IEnumerable<int> roshanKills,
        IEnumerable<LiveTip> recentTips,
        Func<string, string> itemName,
        IReadOnlyList<string>? enemyItems = null)
    {
        var facts = new List<string>();
        if (state?.Hero?.Name is null)
        {
            facts.Add("No live game: Dota 2 hasn't reported a hero. Answer in general terms.");
            return facts;
        }

        var hero = items?.Hero ?? state.Hero.Name.Replace("npc_dota_hero_", "");
        var clock = state.Map?.ClockTime ?? 0;
        facts.Add($"I'm playing {hero}, level {state.Hero.Level}. Game clock {LiveTipRules.Clock(clock)}" +
                  (state.Map?.Daytime == false ? ", night." : "."));

        // Only the parts Dota sent: in some states the player section is partly empty.
        var p = state.Player;
        var parts = new List<string>();
        if (p?.Kills is not null) parts.Add($"K/D/A {p.Kills}/{p.Deaths}/{p.Assists}");
        if (p?.LastHits is not null) parts.Add($"last hits {p.LastHits}");
        if (p?.Gpm is not null) parts.Add($"GPM {p.Gpm}");
        if (p?.Gold is not null) parts.Add($"gold {p.Gold}");
        if (parts.Count > 0) facts.Add(string.Join(", ", parts) + ".");

        if (state.Hero.Alive == false)
            facts.Add($"I'm dead, respawning in {state.Hero.RespawnSeconds} seconds. Buyback costs {state.Hero.BuybackCost}.");
        else if (state.Hero.HealthPercent is { } hp)
            facts.Add($"Health {hp}%, mana {state.Hero.ManaPercent}%.");

        var owned = state.Items?
            .Where(kv => !kv.Value.IsEmpty && !kv.Key.StartsWith("stash", StringComparison.Ordinal))
            .Select(kv => itemName(kv.Value.Name!))
            .ToList() ?? [];
        facts.Add(owned.Count > 0 ? $"My items: {string.Join(", ", owned)}." : "I have no items.");
        if (state.Hero.AghanimsScepter == true || state.Hero.AghanimsShard == true)
            facts.Add($"Aghanim's: {(state.Hero.AghanimsScepter == true ? "Scepter" : "")}{(state.Hero.AghanimsScepter == true && state.Hero.AghanimsShard == true ? " and " : "")}{(state.Hero.AghanimsShard == true ? "Shard" : "")}.");

        if (allies.Count > 0) facts.Add($"My teammates: {string.Join(", ", allies)}.");
        if (items is not null)
        {
            if (items.EnemyThreats.Count > 0)
                facts.Add("Enemies: " + string.Join("; ", items.EnemyThreats.Select(e =>
                    e.Threats.Count > 0 ? $"{e.Enemy} ({string.Join(", ", e.Threats)})" : e.Enemy)) + ".");
            else
                facts.Add("The enemy heroes are not known.");

            if (items.Items.Count > 0)
                facts.Add("Item suggestions from our rules, best first: " + string.Join("; ", items.Items.Take(5).Select(i =>
                    $"{i.Name} ({(i.CanAfford ? "can buy now" : $"{i.RemainingCost} gold left")}: {string.Join(", ", i.Reasons)})")) + ".");
        }

        var rosh = roshanKills.ToList();
        if (rosh.Count > 0)
        {
            var last = rosh.Max();
            facts.Add($"Roshan was last killed at {LiveTipRules.Clock(last)}; it respawns between " +
                      $"{LiveTipRules.Clock(last + LiveTipRules.RoshanMinRespawn)} and {LiveTipRules.Clock(last + LiveTipRules.RoshanMaxRespawn)}.");
        }

        var tips = recentTips.TakeLast(3).Select(t => $"{LiveTipRules.Clock(t.ClockTime)} {t.Text}").ToList();
        if (tips.Count > 0) facts.Add("Tips you already gave me: " + string.Join(" | ", tips));

        if (enemyItems is { Count: > 0 })
        {
            facts.Add("Enemy items seen on screen (first seen at): " + string.Join("; ", enemyItems) + ".");
            facts.Add("Dota doesn't tell us enemy positions or who killed me; enemy items only when I looked at that enemy.");
        }
        else
            facts.Add("Dota doesn't tell us enemy items, positions or who killed me.");
        return facts;
    }
}
