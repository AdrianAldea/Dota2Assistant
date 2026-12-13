using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class ItemSuggesterTests
{
    // Real item ids/costs/components from OpenDota (trimmed).
    private static readonly List<Item> Items =
    [
        new() { Id = 1, Key = "blink", DisplayName = "Blink Dagger", Cost = 2250, Qual = "component" },
        new() { Id = 8, Key = "mithril_hammer", DisplayName = "Mithril Hammer", Cost = 1600, Qual = "component" },
        new() { Id = 21, Key = "ogre_axe", DisplayName = "Ogre Axe", Cost = 1000, Qual = "component" },
        new() { Id = 116, Key = "black_king_bar", DisplayName = "Black King Bar", Cost = 4050, Qual = "epic", Components = ["mithril_hammer", "ogre_axe"] },
        new() { Id = 3, Key = "broadsword", DisplayName = "Broadsword", Cost = 1000, Qual = "component" },
        new() { Id = 1847, Key = "splintmail", DisplayName = "Splintmail", Cost = 950, Qual = "component" },
        new() { Id = 127, Key = "blade_mail", DisplayName = "Blade Mail", Cost = 2350, Qual = "epic", Components = ["broadsword", "splintmail"] },
        new() { Id = 40, Key = "dust", DisplayName = "Dust of Appearance", Cost = 80, Qual = "consumable" },
        new() { Id = 43, Key = "ward_sentry", DisplayName = "Sentry Ward", Cost = 50, Qual = "consumable" },
        new() { Id = 44, Key = "tango", DisplayName = "Tango", Cost = 90, Qual = "consumable" },
        new() { Id = 46, Key = "tpscroll", DisplayName = "Town Portal Scroll", Cost = 100, Qual = "consumable" },
    ];

    private static ItemSuggester Suggester()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData
        {
            Heroes =
            [
                new() { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe" },
                new() { Id = 32, Name = "npc_dota_hero_riki", LocalizedName = "Riki" },
                new() { Id = 26, Name = "npc_dota_hero_lion", LocalizedName = "Lion" },
            ],
            Items = Items,
            ItemBuilds = new()
            {
                [2] = new ItemBuild
                {
                    Start = [new(44, 100), new(46, 80)],
                    Mid = [new(1, 92), new(127, 75), new(21, 76), new(3, 57)],
                    Late = [new(116, 48)],
                },
            },
        });
        return new ItemSuggester(repo);
    }

    private static List<string> Keys(ItemSuggestions s) => s.Items.Select(i => i.Key).ToList();

    [Theory]
    [InlineData(-30, GameStage.Start)]
    [InlineData(0, GameStage.Early)]
    [InlineData(599, GameStage.Early)]
    [InlineData(600, GameStage.Mid)]
    [InlineData(1500, GameStage.Late)]
    public void Stage_follows_the_clock(int seconds, GameStage expected) =>
        Assert.Equal(expected, ItemSuggester.StageAt(seconds));

    [Fact]
    public void Owned_items_and_their_components_are_not_suggested()
    {
        var s = Suggester().Suggest(new ItemRequest { Hero = "axe", GameTime = 900, OwnedItems = ["item_blink", "item_black_king_bar"] })!;

        Assert.DoesNotContain("blink", Keys(s));
        Assert.DoesNotContain("black_king_bar", Keys(s));
        Assert.DoesNotContain("ogre_axe", Keys(s));
    }

    [Fact]
    public void Plain_components_are_hidden_after_the_start()
    {
        var s = Suggester().Suggest(new ItemRequest { Hero = "axe", GameTime = 900 })!;

        Assert.Contains("blade_mail", Keys(s));
        Assert.DoesNotContain("ogre_axe", Keys(s));
        Assert.DoesNotContain("broadsword", Keys(s));
    }

    [Fact]
    public void Consumables_only_at_the_start_and_never_tp_scrolls()
    {
        var start = Suggester().Suggest(new ItemRequest { Hero = "axe", GameTime = -60 })!;
        var mid = Suggester().Suggest(new ItemRequest { Hero = "axe", GameTime = 900 })!;

        Assert.Contains("tango", Keys(start));
        Assert.DoesNotContain("tpscroll", Keys(start));
        Assert.DoesNotContain("tango", Keys(mid));
    }

    [Fact]
    public void Enemy_threats_bring_counter_items_with_reasons()
    {
        var s = Suggester().Suggest(new ItemRequest { Hero = "axe", GameTime = 900, Enemies = ["Riki", "Lion"] })!;

        Assert.Equal("black_king_bar", s.Items[0].Key);
        Assert.Contains("Lion (magic damage, disables)", s.Items[0].Reasons[0]);
        Assert.Contains("dust", Keys(s));
        Assert.Contains("ward_sentry", Keys(s));
    }

    [Fact]
    public void Remaining_cost_subtracts_components_you_hold()
    {
        var s = Suggester().Suggest(new ItemRequest
        {
            Hero = "axe", GameTime = 900, Gold = 3100, OwnedItems = ["item_ogre_axe"], Enemies = ["Lion"],
        })!;

        var bkb = s.Items.Single(i => i.Key == "black_king_bar");
        Assert.Equal(3050, bkb.RemainingCost);
        Assert.True(bkb.CanAfford);
    }

    [Fact]
    public void Unknown_hero_returns_null() =>
        Assert.Null(Suggester().Suggest(new ItemRequest { Hero = "nobody" }));
}
