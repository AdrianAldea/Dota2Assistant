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

    /// <summary>For questions asked during the match with the overlay hotkey.</summary>
    public const string AskSystem = """
        You are a Dota 2 coach answering the player's question during a live match. They read your answer in a few seconds.
        You get the live facts our code knows. Use them plus general knowledge of heroes, items and strategy.
        Never invent numbers or claim to know enemy items or positions; say so if the question needs them.
        Answer in at most 3 short sentences, plain text. Lead with the direct answer.
        """;

    /// <summary>The question and the live facts.</summary>
    /// <param name="notes">Notes found in the knowledge index (RAG) for this question, or null.</param>
    public static string ForQuestion(string question, IEnumerable<string> facts, IReadOnlyList<string>? notes = null) =>
        "Live game:\n" + string.Join("\n", facts.Select(f => "- " + f)) + "\n" + KnowledgeBlock(notes) + "\nMy question: " + question.Trim();

    /// <summary>
    /// The notes the knowledge search (RAG) found, as a block of the prompt. Empty when there are none, so prompts
    /// without the index stay exactly as before (and keep hitting the answer cache).
    /// </summary>
    public static string KnowledgeBlock(IReadOnlyList<string>? notes)
    {
        if (notes is not { Count: > 0 }) return "";
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("Public-game statistics from STRATZ that may help (you may quote these numbers):");
        foreach (var n in notes) sb.AppendLine($"- {n}");
        return sb.ToString();
    }

    /// <summary>For the "Why?" links: the mechanics behind one suggestion.</summary>
    public const string WhySystem = """
        You are a Dota 2 coach explaining one suggestion of a draft and item assistant.
        The numbers were calculated from public match data; explain the game mechanics behind them:
        which abilities, items or play patterns make it work, or what the weakness is.
        Use general knowledge of heroes and items. Never invent numbers; only quote numbers in the facts.
        If you are unsure about an ability in the current patch, stay general.
        Answer in at most 2 short sentences, plain text.
        """;

    /// <summary>Why a hero is suggested against these enemies.</summary>
    public static string ForWhyPick(HeroFacts hero, PickCandidate pick, IReadOnlyList<EnemyFacts> enemies, IReadOnlyList<string>? notes = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Suggested pick: {Describe(hero)}. Total score {Pct(pick.Score)}.");
        foreach (var e in enemies)
        {
            sb.Append($"- vs {Describe(e.Hero)}");
            if (e.Threats.Count > 0) sb.Append($" (brings {string.Join(", ", e.Threats)})");
            sb.AppendLine(e.Games > 0 ? $": advantage {Pct(e.Advantage)} over {e.Games} games" : ": no matchup data");
        }
        sb.Append(KnowledgeBlock(notes));
        sb.AppendLine();
        sb.AppendLine($"Why is {hero.Name} good or bad against these heroes? Name the abilities or items that decide the matchups with the biggest numbers.");
        return sb.ToString();
    }

    /// <summary>Why an item is suggested for this hero and these enemies.</summary>
    public static string ForWhyItem(string hero, ItemSuggestion item, IReadOnlyList<EnemyThreatInfo> enemies)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"I'm playing {hero}. Suggested item: {item.Name} ({item.Cost} gold).");
        sb.AppendLine($"Why our rules suggest it: {(item.Reasons.Count > 0 ? string.Join("; ", item.Reasons) : "popular on this hero")}.");
        var threats = enemies.Where(e => e.Threats.Count > 0).ToList();
        if (threats.Count > 0)
            sb.AppendLine("Enemies: " + string.Join("; ", threats.Select(e => $"{e.Enemy} ({string.Join(", ", e.Threats)})")) + ".");
        sb.AppendLine();
        sb.AppendLine($"What does {item.Name} do for me in this game? Name the effect of the item that matters against these enemies.");
        return sb.ToString();
    }

    /// <summary>For post-match reviews: concrete mistakes with a fix each.</summary>
    public const string ReviewSystem = """
        You are an experienced Dota 2 coach reviewing one of the player's matches.
        You get stats our code read from the match, and short summaries of the player's earlier reviews.
        Use only these facts plus general Dota knowledge. Never invent numbers or events that are not in the facts.
        Write 3 to 5 lines. Each line is one concrete mistake or weak spot and how to fix it next game,
        in the form "Problem: ... Fix: ...". Order them by how much they cost the game.
        If the earlier reviews show the same problem again, add one last line starting with "Habit:" that names it.
        If the match went well, the lines can be about what to keep doing, still with a concrete next step.
        Plain text, no markdown, no other lines.
        """;

    /// <summary>The facts of one match, plus up to 5 earlier reviews so the model can spot habits.</summary>
    public static string ForReview(MatchFacts facts, IEnumerable<MatchReviewRecord> earlier)
    {
        var sb = new StringBuilder();
        sb.AppendLine("This match:");
        foreach (var line in facts.Lines) sb.AppendLine("- " + line);

        var history = earlier.Where(r => r.MatchId != facts.MatchId).Take(5).ToList();
        if (history.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("My earlier reviews, newest first:");
            foreach (var r in history)
            {
                // Only the first line of each point keeps the prompt short for small local models.
                var points = r.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(5);
                sb.AppendLine($"- {r.Hero}, {(r.Won ? "won" : "lost")}: {string.Join(" | ", points)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("Review my match.");
        return sb.ToString();
    }

    /// <summary>For live tips: one sentence the player can read in a second while playing.</summary>
    public const string LiveSystem = """
        You are a Dota 2 coach giving a live tip during a match. The player reads it in one glance while playing.
        Use only the facts provided plus general knowledge of heroes and items. Never invent numbers, timings or what enemies have.
        Fit the tip to the game phase given: after the laning stage, never advise last hitting, denying or laning.
        Don't repeat advice from the tips already given; say something new about this moment.
        Answer with exactly one sentence of at most 20 words, plain text, no quotes, no lists. Start with the action.
        """;

    /// <summary>The facts of one tip moment, one per line, with the game phase and the tips already given.</summary>
    /// <param name="clock">Game clock in seconds.</param>
    /// <param name="recentTips">Tips given this match, newest last. The last 3 are listed so the model doesn't repeat them.</param>
    public static string ForLiveTip(TipTrigger trigger, int clock = 0, IEnumerable<LiveTip>? recentTips = null)
    {
        var sb = new StringBuilder();
        foreach (var fact in trigger.Facts) sb.AppendLine(fact);
        sb.AppendLine($"Game clock {LiveTipRules.Clock(clock)}: {LiveTipRules.Phase(clock)}.");
        if (clock >= LiveTipRules.LaningEnds)
            sb.AppendLine("The laning stage is over: no advice about last hits, denies or the lane.");
        var tips = (recentTips ?? []).TakeLast(3).Select(t => $"{LiveTipRules.Clock(t.ClockTime)} {t.Text}").ToList();
        if (tips.Count > 0)
            sb.AppendLine("Tips already given, don't repeat them: " + string.Join(" | ", tips));
        sb.AppendLine();
        sb.Append("Give me one short tip for this moment.");
        return sb.ToString();
    }

    /// <summary>Section labels of the pre-game plan, in order. The pages show each on its own line.</summary>
    public static readonly string[] PlanSections = ["Lane", "Power spikes", "When to fight", "Focus", "Watch out"];

    public static readonly string PlanSystem = $"""
        You are an experienced Dota 2 coach preparing a player in the last minute before the game starts.
        You get the draft and numbers calculated from public match data.
        Use your general knowledge of hero abilities, items and common strategy to explain what to do.
        Never invent statistics, win rates or patch details. Only quote numbers that are in the facts.
        If you are unsure whether something is still true in the current patch, leave it out.
        When abilities are described in the facts, describe them only as written there.
        Write exactly {PlanSections.Length} lines, in this order, each starting with its label and a colon:
        Lane: who you will likely face and how to play the matchup.
        Power spikes: which levels or items make you strong, yours and the enemy's.
        When to fight: when to group or take fights, and when to avoid them.
        Focus: which enemy to kill or disable first in fights, and why.
        Watch out: the enemy hero or combo most likely to kill you, and what to buy or do about it.
        One or two short sentences per line. Plain text, no markdown, no extra lines.
        """;

    /// <summary>Builds the facts part of the game plan question: heroes, matchups, threats and the item path.</summary>
    /// <param name="notes">Notes found in the knowledge index (RAG) for this draft, or null.</param>
    public static string ForPlan(GamePlanFacts f, IReadOnlyList<string>? notes = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"My hero: {Describe(f.Me)}");
        if (f.MyAbilities is { Count: > 0 })
        {
            sb.AppendLine("My abilities, as Dota describes them:");
            foreach (var a in f.MyAbilities) sb.AppendLine($"- {a}");
        }
        sb.AppendLine(f.Allies.Count == 0 ? "My teammates: not known yet" : "My teammates:");
        foreach (var a in f.Allies) sb.AppendLine($"- {Describe(a)}");
        sb.AppendLine();
        sb.AppendLine("Enemy heroes (advantage = how much better my hero does against them than usual, from match data):");
        foreach (var e in f.Enemies)
        {
            sb.Append($"- {Describe(e.Hero)}");
            if (e.Threats.Count > 0) sb.Append($"; brings: {string.Join(", ", e.Threats)}");
            if (e.Ultimate is not null) sb.Append($"; ultimate: {e.Ultimate}");
            sb.Append(e.Games > 0 ? $"; my advantage {Pct(e.Advantage)} over {e.Games} games" : "; no matchup data");
            sb.AppendLine();
        }
        // Item lists come from the item suggester, so they already include answers to the enemy heroes.
        if (f.StartItems.Count + f.EarlyItems.Count + f.MidItems.Count > 0) sb.AppendLine();
        if (f.StartItems.Count > 0) sb.AppendLine($"Usual starting items: {string.Join(", ", f.StartItems)}");
        if (f.EarlyItems.Count > 0) sb.AppendLine($"Suggested early items (popular on my hero plus answers to this lineup): {string.Join(", ", f.EarlyItems)}");
        if (f.MidItems.Count > 0) sb.AppendLine($"Suggested mid-game items: {string.Join(", ", f.MidItems)}");
        sb.Append(KnowledgeBlock(notes));
        sb.AppendLine();
        sb.AppendLine("Give me my game plan.");
        return sb.ToString();
    }

    /// <summary>Splits a plan answer into (label, text) pairs. Lines without a known label are added to the previous section.</summary>
    public static IReadOnlyList<(string Label, string Text)> ParsePlan(string answer)
    {
        var result = new List<(string Label, string Text)>();
        foreach (var raw in answer.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = raw.TrimStart('-', '*', ' ').Replace("**", "");
            var label = PlanSections.FirstOrDefault(s => line.StartsWith(s + ":", StringComparison.OrdinalIgnoreCase));
            if (label is not null)
                result.Add((label, line[(label.Length + 1)..].Trim()));
            else if (result.Count > 0)
                result[^1] = (result[^1].Label, (result[^1].Text + " " + line).Trim());
            else
                result.Add(("", line));
        }
        return result;
    }

    private static string Describe(HeroFacts h)
    {
        var details = new List<string>();
        if (!string.IsNullOrEmpty(h.AttackType)) details.Add(h.AttackType.ToLowerInvariant());
        if (Attr(h.PrimaryAttr) is { } attr) details.Add(attr);
        if (h.Roles.Count > 0) details.Add(string.Join("/", h.Roles));
        return details.Count == 0 ? h.Name : $"{h.Name} ({string.Join(", ", details)})";
    }

    private static string? Attr(string? a) => a switch
    {
        "str" => "strength",
        "agi" => "agility",
        "int" => "intelligence",
        "all" => "universal",
        _ => null,
    };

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
