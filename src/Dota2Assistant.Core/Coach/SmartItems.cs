using System.Text;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Coach;

/// <summary>One of the coach's top picks: an item from the rule-based list, and why it fits this game.</summary>
public sealed record SmartItem(ItemSuggestion Item, string Reason);

/// <summary>
/// The coach re-ranks the rule-based item suggestions for the exact game: your items, level, K/D/A, the clock and
/// the enemies. It may only choose from our list, so it can't invent items or costs; anything else it writes is dropped.
/// </summary>
public static class SmartItems
{
    /// <summary>How many candidates the model chooses from, and how many it picks.</summary>
    public const int Candidates = 8, Picks = 3;

    public const string System = """
        You are a Dota 2 coach choosing the player's next items during a live match.
        You get the live game and a list of candidate items with why our rules suggest them.
        Choose the 3 best next items for this exact game, best first, only from the candidate list.
        Think about what the enemies do, what I already have, how the game is going and my role.
        Answer with exactly 3 lines in the form "Item name: reason", the reason at most 12 words.
        Use the item names exactly as listed. No other text.
        """;

    /// <summary>The live facts and the numbered candidates.</summary>
    public static string Prompt(IEnumerable<string> facts, IReadOnlyList<ItemSuggestion> candidates)
    {
        var sb = new StringBuilder("Live game:\n");
        foreach (var f in facts) sb.AppendLine("- " + f);
        sb.AppendLine();
        sb.AppendLine("Candidate items (cost left to pay; why our rules suggest it):");
        foreach (var i in candidates.Take(Candidates))
            sb.AppendLine($"- {i.Name} ({i.RemainingCost} gold; {(i.Reasons.Count > 0 ? string.Join(", ", i.Reasons) : "popular")})");
        sb.AppendLine();
        sb.AppendLine("Which 3 should I get next?");
        return sb.ToString();
    }

    /// <summary>
    /// Reads the model's lines back into items from the candidate list. Lines naming anything else are dropped,
    /// so the result can have fewer than 3 items (the caller then falls back to the rules' order).
    /// </summary>
    public static IReadOnlyList<SmartItem> Parse(string answer, IReadOnlyList<ItemSuggestion> candidates)
    {
        var picks = new List<SmartItem>();
        foreach (var raw in answer.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // Accept "1. Name: reason", "- **Name** — reason" and similar.
            var line = raw.TrimStart('-', '*', '•', ' ', '1', '2', '3', '4', '5', '.', ')').Replace("**", "").Trim();
            var item = candidates
                .Where(c => line.StartsWith(c.Name, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Name.Length) // "Dust of Appearance" before "Dust"
                .FirstOrDefault();
            if (item is null || picks.Any(p => p.Item.Key == item.Key)) continue;

            var reason = line[item.Name.Length..].TrimStart(':', '-', '–', '—', ' ').Trim();
            picks.Add(new SmartItem(item, reason));
            if (picks.Count == Picks) break;
        }
        return picks;
    }
}
