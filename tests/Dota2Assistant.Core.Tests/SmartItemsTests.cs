using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class SmartItemsTests
{
    private static ItemSuggestion I(string key, string name, int cost, params string[] reasons) =>
        new(key, name, cost, cost, false, 0, reasons);

    private static readonly ItemSuggestion[] Candidates =
    [
        I("black_king_bar", "Black King Bar", 4050, "vs Lion (disables)"),
        I("dust", "Dust of Appearance", 80, "vs Riki (invisible)"),
        I("blink", "Blink Dagger", 2250),
        I("heart", "Heart of Tarrasque", 5000, "popular late item on Axe"),
    ];

    [Fact]
    public void Prompt_lists_the_candidates_with_cost_and_reasons()
    {
        var prompt = SmartItems.Prompt(["I'm playing Axe, level 12."], Candidates);

        Assert.Contains("- I'm playing Axe, level 12.", prompt);
        Assert.Contains("- Black King Bar (4050 gold; vs Lion (disables))", prompt);
        Assert.Contains("- Blink Dagger (2250 gold; popular)", prompt);
    }

    [Fact]
    public void Parse_reads_names_and_reasons_in_order()
    {
        var picks = SmartItems.Parse("""
            1. **Blink Dagger**: start fights on Lion before he can disable you.
            2. Dust of Appearance — Riki is invisible.
            - Black King Bar: Lion's stun and hex.
            """, Candidates);

        Assert.Equal(["blink", "dust", "black_king_bar"], picks.Select(p => p.Item.Key));
        Assert.Equal("start fights on Lion before he can disable you.", picks[0].Reason);
        Assert.Equal("Riki is invisible.", picks[1].Reason);
    }

    [Fact]
    public void Parse_drops_invented_items_and_duplicates()
    {
        var picks = SmartItems.Parse("Divine Rapier: kill everyone.\nBlink Dagger: initiate.\nBlink Dagger: again.\nSure! Here you go.", Candidates);

        Assert.Equal("blink", Assert.Single(picks).Item.Key);
    }

    [Fact]
    public void Parse_stops_at_three()
    {
        var picks = SmartItems.Parse("Blink Dagger: a\nBlack King Bar: b\nDust of Appearance: c\nHeart of Tarrasque: d", Candidates);

        Assert.Equal(3, picks.Count);
    }
}
