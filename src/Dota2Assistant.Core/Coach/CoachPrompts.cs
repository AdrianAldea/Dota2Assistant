using System.Globalization;
using System.Text;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Coach;

/// <summary>
/// Turns the numbers our own code calculated into prompts. Claude explains and prioritises;
/// it never sees raw match data and is told not to invent numbers.
/// </summary>
public static class CoachPrompts
{
    public const string System = """
        You are a concise Dota 2 coach giving advice during a live game.
        Use only the facts and numbers provided. Never invent statistics, win rates or patch details.
        Win-rate "advantage" means how much better a hero does against that enemy than it usually does.
        Answer in at most 4 short sentences, plain text, no lists or headings.
        Be direct and practical: what to do and why.
        """;

    public static string ForDraft(DraftSuggestion s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Draft so far.");
        sb.AppendLine($"Enemy heroes: {Names(s.Enemies)}");
        sb.AppendLine($"My team: {Names(s.Allies)}");
        sb.AppendLine();
        sb.AppendLine("Top pick candidates calculated from match data (score = total advantage vs the enemies + patch strength + comfort bonus):");
        foreach (var p in s.Picks.Take(5))
        {
            sb.Append($"- {p.Hero.LocalizedName}: score {Pct(p.Score)}");
            if (p.IsComfort) sb.Append(", one of my comfort heroes");
            sb.AppendLine();
            foreach (var v in p.VsEnemies.Where(v => v.Games > 0))
                sb.AppendLine($"    vs {v.Enemy}: advantage {Pct(v.Advantage)} over {v.Games} games");
        }
        sb.AppendLine();
        sb.AppendLine("Which one should I pick and why? Mention what the pick does against the enemy lineup and how it fits my team.");
        return sb.ToString();
    }

    public static string ForItems(ItemSuggestions s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"I'm playing {s.Hero}. Game stage: {s.Stage}. I have {s.Gold} gold.");
        var threats = s.EnemyThreats.Where(t => t.Threats.Count > 0).ToList();
        if (threats.Count > 0)
        {
            sb.AppendLine("Enemy heroes and what they bring:");
            foreach (var t in threats)
                sb.AppendLine($"- {t.Enemy}: {string.Join(", ", t.Threats)}");
        }
        sb.AppendLine();
        sb.AppendLine("Item candidates, best first (cost left = after components I already have):");
        foreach (var i in s.Items.Take(6))
            sb.AppendLine($"- {i.Name}: {i.RemainingCost} gold left{(i.CanAfford ? " (can buy now)" : "")}; {string.Join("; ", i.Reasons)}");
        sb.AppendLine();
        sb.AppendLine("What should I buy next and why? If something cheap matters right now (like detection), say so first.");
        return sb.ToString();
    }

    private static string Names(IReadOnlyList<HeroRef> heroes) =>
        heroes.Count == 0 ? "none yet" : string.Join(", ", heroes.Select(h => h.LocalizedName));

    private static string Pct(double v) =>
        (v >= 0 ? "+" : "") + (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
