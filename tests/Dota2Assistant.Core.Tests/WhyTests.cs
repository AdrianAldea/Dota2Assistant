using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class WhyTests
{
    [Fact]
    public void Pick_prompt_lists_each_matchup_with_threats()
    {
        var hero = new HeroFacts("Necrophos", "int", "Ranged", ["Carry", "Durable"]);
        var pick = new PickCandidate(new HeroRef(36, "npc_dota_hero_necrolyte", "Necrophos"), 0.132, 0.1, 0.03, false, [], "");
        var enemies = new[]
        {
            new EnemyFacts(new HeroFacts("Anti-Mage", "agi", "Melee", ["Carry"]), ["escapes", "illusions/summons"], 400, 0.09),
            new EnemyFacts(new HeroFacts("Lion", "int", "Ranged", ["Support"]), [], 0, 0),
        };

        var prompt = CoachPrompts.ForWhyPick(hero, pick, enemies);

        Assert.Contains("Suggested pick: Necrophos (ranged, intelligence, Carry/Durable). Total score +13.2%.", prompt);
        Assert.Contains("- vs Anti-Mage (melee, agility, Carry) (brings escapes, illusions/summons): advantage +9.0% over 400 games", prompt);
        Assert.Contains("- vs Lion (ranged, intelligence, Support): no matchup data", prompt);
    }

    [Fact]
    public void Item_prompt_has_the_rule_reasons_and_enemy_threats()
    {
        var item = new ItemSuggestion("black_king_bar", "Black King Bar", 4050, 4050, false, 0.5, ["vs Lion (disables)", "popular mid item on Axe"]);

        var prompt = CoachPrompts.ForWhyItem("Axe", item, [new EnemyThreatInfo("Lion", ["magic damage", "disables"]), new EnemyThreatInfo("Axe", [])]);

        Assert.Contains("Suggested item: Black King Bar (4050 gold).", prompt);
        Assert.Contains("Why our rules suggest it: vs Lion (disables); popular mid item on Axe.", prompt);
        Assert.Contains("Enemies: Lion (magic damage, disables).", prompt);
    }

    [Fact]
    public void Matchups_resolve_the_hero_and_enemies()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData
        {
            Heroes =
            [
                new Hero { Id = 1, Name = "npc_dota_hero_antimage", LocalizedName = "Anti-Mage" },
                new Hero { Id = 36, Name = "npc_dota_hero_necrolyte", LocalizedName = "Necrophos" },
            ],
            Matchups = new() { [36] = [new Matchup(1, 400, 260)] },
        });
        var builder = new GamePlanBuilder(repo, new PickSuggester(repo, new DraftOptions()), new ItemSuggester(repo));

        var m = builder.Matchups("36", ["Anti-Mage", "Necrophos"])!.Value;

        Assert.Equal("Necrophos", m.Hero.Name);
        Assert.Equal("Anti-Mage", Assert.Single(m.Enemies).Hero.Name);
        Assert.Equal(400, m.Enemies[0].Games);
        Assert.Null(builder.Matchups("Nobody", ["Anti-Mage"]));
    }
}
