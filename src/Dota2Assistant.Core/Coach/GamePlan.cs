using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Coach;

public sealed record GamePlanRequest
{
    /// <summary>Your hero, any name form. Empty = the hero Dota 2 reports.</summary>
    public string? Hero { get; init; }

    /// <summary>Your teammates. Empty = the saved draft.</summary>
    public List<string> Allies { get; init; } = [];

    /// <summary>Empty = the saved draft.</summary>
    public List<string> Enemies { get; init; } = [];
}

public sealed record HeroFacts(string Name, string? PrimaryAttr, string? AttackType, IReadOnlyList<string> Roles);

/// <summary>One enemy, what it brings, and how your hero does against it in match data.</summary>
/// <param name="Ultimate">The enemy's ultimate as Dota describes it ("Duel: ..."), or null when not downloaded.</param>
public sealed record EnemyFacts(HeroFacts Hero, IReadOnlyList<string> Threats, int Games, double Advantage, string? Ultimate = null);

/// <summary>Everything our own code knows about the draft, for Claude to turn into a plan.</summary>
public sealed record GamePlanFacts(
    HeroFacts Me,
    IReadOnlyList<HeroFacts> Allies,
    IReadOnlyList<EnemyFacts> Enemies,
    IReadOnlyList<string> StartItems,
    IReadOnlyList<string> EarlyItems,
    IReadOnlyList<string> MidItems,
    IReadOnlyList<string> UnknownHeroes,
    IReadOnlyList<string>? MyAbilities = null);

/// <summary>Collects the facts for a pre-game plan: heroes, matchups, threats and the usual item path.</summary>
public sealed class GamePlanBuilder(DotaDataRepository data, PickSuggester picks, ItemSuggester items)
{
    /// <returns>Null when <paramref name="hero"/> is unknown.</returns>
    public GamePlanFacts? Build(string hero, IEnumerable<string> allies, IEnumerable<string> enemies)
    {
        var me = Find(hero);
        if (me is null) return null;

        var unknown = new List<string>();
        var enemyHeroes = ResolveAll(enemies, unknown).Where(h => h.Id != me.Id).Take(5).ToList();
        var allyHeroes = ResolveAll(allies, unknown)
            .Where(h => h.Id != me.Id && enemyHeroes.All(e => e.Id != h.Id)).Take(4).ToList();

        var vs = picks.Evaluate(me, enemyHeroes).VsEnemies;
        var enemyFacts = enemyHeroes.Select((e, i) => new EnemyFacts(
            Facts(e),
            EnemyThreats.For(e.Name).Select(ItemRules.Describe).ToList(),
            vs[i].Games,
            vs[i].Advantage,
            data.GetAbilities(e).FirstOrDefault(a => a.IsUltimate) is { } ult ? Describe(ult) : null)).ToList();

        var enemyNames = enemyHeroes.Select(e => e.Name).ToList();
        return new GamePlanFacts(
            Facts(me),
            allyHeroes.Select(Facts).ToList(),
            enemyFacts,
            ItemNames(me, enemyNames, gameTime: -60, top: 5),
            ItemNames(me, enemyNames, gameTime: 5 * 60, top: 4),
            ItemNames(me, enemyNames, gameTime: 15 * 60, top: 4),
            unknown,
            // Dota's own ability texts, so the plan describes abilities correctly instead of from the model's memory.
            data.GetAbilities(me).Select(a => (a.IsUltimate ? "(ultimate) " : "") + Describe(a)).ToList());
    }

    /// <summary>Facts for one hero against these enemies (for the "Why?" links). Null when the hero is unknown.</summary>
    public (HeroFacts Hero, PickCandidate Pick, IReadOnlyList<EnemyFacts> Enemies)? Matchups(string hero, IEnumerable<string> enemies)
    {
        var me = Find(hero);
        if (me is null) return null;
        var enemyHeroes = ResolveAll(enemies, []).Where(h => h.Id != me.Id).Take(5).ToList();
        var pick = picks.Evaluate(me, enemyHeroes);
        var facts = enemyHeroes.Select((e, i) => new EnemyFacts(
            Facts(e), EnemyThreats.For(e.Name).Select(ItemRules.Describe).ToList(), pick.VsEnemies[i].Games, pick.VsEnemies[i].Advantage)).ToList();
        return (Facts(me), pick, facts);
    }

    private List<string> ItemNames(Hero me, List<string> enemies, int gameTime, int top) =>
        items.Suggest(new ItemRequest { Hero = me.Name, GameTime = gameTime, Enemies = enemies, Top = top })?
            .Items.Select(i => i.Name).ToList() ?? [];

    private Hero? Find(string name) => data.Resolve(name);

    private List<Hero> ResolveAll(IEnumerable<string> names, List<string> unknown)
    {
        var heroes = new List<Hero>();
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            var hero = Find(name);
            if (hero is null) unknown.Add(name);
            else if (heroes.All(h => h.Id != hero.Id)) heroes.Add(hero);
        }
        return heroes;
    }

    private static string Describe(AbilityInfo a) => a.Description.Length > 0 ? $"{a.Name}: {a.Description}" : a.Name;

    private static HeroFacts Facts(Hero h) => new(h.LocalizedName, h.PrimaryAttr, h.AttackType, h.Roles);
}
