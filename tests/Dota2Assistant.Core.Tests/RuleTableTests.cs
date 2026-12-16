using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

/// <summary>Checks on the hand-written rule tables, so a typo in a hero or item key fails a test instead of silently doing nothing.</summary>
public class RuleTableTests
{
    private static bool IsKey(string key) =>
        key.Length > 0 && key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_') && !key.StartsWith("item_") && !key.StartsWith("npc_");

    [Fact]
    public void Hero_keys_are_short_lowercase_names()
    {
        Assert.All(EnemyThreats.ByHero.Keys, k => Assert.True(IsKey(k), k));
    }

    [Fact]
    public void Every_listed_hero_brings_at_least_one_threat_without_repeats()
    {
        Assert.All(EnemyThreats.ByHero, kv =>
        {
            Assert.NotEmpty(kv.Value);
            Assert.Equal(kv.Value.Length, kv.Value.Distinct().Count());
        });
    }

    [Fact]
    public void Item_keys_in_the_rules_are_short_lowercase_names()
    {
        Assert.All(ItemRules.Answers.Values.SelectMany(a => a).Select(a => a.ItemKey), k => Assert.True(IsKey(k), k));
        Assert.All(EnemyItemThreats.ByItem.Keys, k => Assert.True(IsKey(k), k));
    }

    [Fact]
    public void Every_threat_has_answers_and_a_description()
    {
        foreach (var threat in Enum.GetValues<Threat>())
        {
            Assert.True(ItemRules.Answers.TryGetValue(threat, out var answers), $"{threat} has no answers");
            Assert.NotEmpty(answers!);
            Assert.NotEqual(threat.ToString(), ItemRules.Describe(threat));
        }
    }

    [Fact]
    public void Answer_weights_are_between_zero_and_one()
    {
        Assert.All(ItemRules.Answers.Values.SelectMany(a => a), a => Assert.InRange(a.Weight, 0.01, 1.0));
    }

    [Fact]
    public void Answers_to_one_threat_are_not_repeated()
    {
        Assert.All(ItemRules.Answers, kv => Assert.Equal(kv.Value.Length, kv.Value.DistinctBy(a => a.ItemKey).Count()));
    }

    [Theory]
    [InlineData("npc_dota_hero_riki", Threat.Invisible)]
    [InlineData("riki", Threat.Invisible)]
    [InlineData("npc_dota_hero_clinkz", Threat.Invisible)]
    [InlineData("npc_dota_hero_phantom_assassin", Threat.Evasion)]
    public void Threats_are_found_with_or_without_the_prefix(string hero, Threat expected) =>
        Assert.Contains(expected, EnemyThreats.For(hero));

    [Fact]
    public void Unknown_heroes_and_items_add_no_threats()
    {
        Assert.Empty(EnemyThreats.For("npc_dota_hero_not_real"));
        Assert.Empty(EnemyItemThreats.For("item_not_real"));
    }

    [Theory]
    [InlineData("item_dagon_3")]
    [InlineData("dagon_5")]
    [InlineData("dagon")]
    public void Every_dagon_level_counts_as_magic_burst(string key) =>
        Assert.Equal([Threat.MagicBurst], EnemyItemThreats.For(key));

    [Theory]
    [InlineData(-90, GameStage.Start)]
    [InlineData(0, GameStage.Early)]
    [InlineData(599, GameStage.Early)]
    [InlineData(600, GameStage.Mid)]
    [InlineData(1499, GameStage.Mid)]
    [InlineData(1500, GameStage.Late)]
    public void Item_stage_follows_the_clock(int clock, GameStage stage) => Assert.Equal(stage, ItemSuggester.StageAt(clock));
}
