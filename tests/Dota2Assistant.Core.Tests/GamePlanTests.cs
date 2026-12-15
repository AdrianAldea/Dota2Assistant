using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class GamePlanTests
{
    private static GamePlanFacts Facts() => new(
        Me: new HeroFacts("Monkey King", "agi", "Melee", ["Carry", "Escape"]),
        Allies: [new HeroFacts("Lion", "int", "Ranged", ["Support", "Disabler"])],
        Enemies:
        [
            new EnemyFacts(new HeroFacts("Shadow Fiend", "agi", "Ranged", ["Carry", "Nuker"]), ["magic damage"], 812, -0.021),
            new EnemyFacts(new HeroFacts("Riki", "agi", "Melee", ["Carry"]), ["invisible"], 0, 0),
        ],
        StartItems: ["Tango", "Quelling Blade"],
        EarlyItems: ["Power Treads"],
        MidItems: ["Black King Bar"],
        UnknownHeroes: []);

    [Fact]
    public void Plan_prompt_contains_heroes_matchups_and_items()
    {
        var prompt = CoachPrompts.ForPlan(Facts());

        Assert.Contains("My hero: Monkey King (melee, agility, Carry/Escape)", prompt);
        Assert.Contains("- Lion (ranged, intelligence, Support/Disabler)", prompt);
        Assert.Contains("- Shadow Fiend (ranged, agility, Carry/Nuker); brings: magic damage; my advantage -2.1% over 812 games", prompt);
        Assert.Contains("- Riki (melee, agility, Carry); brings: invisible; no matchup data", prompt);
        Assert.Contains("Usual starting items: Tango, Quelling Blade", prompt);
        Assert.Contains("Suggested mid-game items: Black King Bar", prompt);
    }

    [Fact]
    public void Plan_without_teammates_says_so()
    {
        var prompt = CoachPrompts.ForPlan(Facts() with { Allies = [] });

        Assert.Contains("My teammates: not known yet", prompt);
    }

    [Fact]
    public void System_prompt_asks_for_every_section()
    {
        foreach (var section in CoachPrompts.PlanSections)
            Assert.Contains(section + ":", CoachPrompts.PlanSystem);
    }

    [Fact]
    public void Answer_is_split_into_sections()
    {
        var sections = CoachPrompts.ParsePlan("""
            **Lane:** Play safe against SF's raze harass.
            Stay behind creeps.
            - Power spikes: Level 6 and Battle Fury.

            when to fight: After BKB.
            """);

        Assert.Equal(3, sections.Count);
        Assert.Equal(("Lane", "Play safe against SF's raze harass. Stay behind creeps."), sections[0]);
        Assert.Equal(("Power spikes", "Level 6 and Battle Fury."), sections[1]);
        Assert.Equal(("When to fight", "After BKB."), sections[2]);
    }

    [Fact]
    public void Text_before_any_label_is_kept()
    {
        var sections = CoachPrompts.ParsePlan("Here is your plan.\nFocus: Kill Lion first.");

        Assert.Equal(("", "Here is your plan."), sections[0]);
        Assert.Equal(("Focus", "Kill Lion first."), sections[1]);
    }

    // Necrophos wins 65% against Anti-Mage; every other matchup is 50%.
    private static DotaDataRepository Repo()
    {
        static Hero H(int id, string key, string name, params string[] roles) =>
            new() { Id = id, Name = "npc_dota_hero_" + key, LocalizedName = name, Roles = roles, AttackType = "Melee", PrimaryAttr = "str", PubPicks = 1000, PubWins = 500 };

        var heroes = new List<Hero>
        {
            H(1, "antimage", "Anti-Mage", "Carry"),
            H(2, "axe", "Axe", "Initiator"),
            H(36, "necrolyte", "Necrophos", "Carry"),
            H(32, "riki", "Riki", "Carry"),
        };
        var matchups = heroes.ToDictionary(h => h.Id, h => heroes.Where(e => e.Id != h.Id)
            .Select(e => (h.Id, e.Id) == (36, 1) ? new Matchup(e.Id, 400, 260) : new Matchup(e.Id, 200, 100)).ToList());

        var repo = new DotaDataRepository();
        repo.Replace(new DotaData { Heroes = heroes, Matchups = matchups });
        return repo;
    }

    private static GamePlanBuilder Builder(DotaDataRepository repo) =>
        new(repo, new PickSuggester(repo, new DraftOptions()), new ItemSuggester(repo));

    [Fact]
    public void Builder_collects_matchups_and_threats()
    {
        var facts = Builder(Repo()).Build("npc_dota_hero_necrolyte", allies: ["Axe"], enemies: ["Anti-Mage", "riki", "Nobody"])!;

        Assert.Equal("Necrophos", facts.Me.Name);
        Assert.Equal("Axe", Assert.Single(facts.Allies).Name);
        Assert.Equal(["Anti-Mage", "Riki"], facts.Enemies.Select(e => e.Hero.Name));
        Assert.True(facts.Enemies[0].Advantage > 0.05);
        Assert.Contains("invisible", facts.Enemies[1].Threats);
        Assert.Equal(["Nobody"], facts.UnknownHeroes);
    }

    [Fact]
    public void Builder_ignores_my_own_hero_in_the_lists_and_unknown_heroes_return_null()
    {
        var builder = Builder(Repo());

        Assert.Null(builder.Build("Nobody", [], ["Axe"]));
        Assert.Empty(builder.Build("Axe", allies: ["Axe"], enemies: ["Axe"])!.Enemies);
    }
}
