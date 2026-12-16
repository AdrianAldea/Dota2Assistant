using Dota2Assistant.Core.Data;

namespace Dota2Assistant.Core.Draft;

public sealed class DraftOptions
{
    public const string Section = "Draft";

    /// <summary>Heroes you play well. They get <see cref="ComfortBonus"/> added to their score.</summary>
    public List<string> ComfortHeroes { get; set; } = [];

    /// <summary>Bonus for a comfort hero, in win-rate points (0.03 = +3%).</summary>
    public double ComfortBonus { get; set; } = 0.03;

    /// <summary>How much the hero's overall public win rate counts compared with the counters.</summary>
    public double StrengthWeight { get; set; } = 0.5;

    /// <summary>
    /// Pulls matchup win rates with few games toward the hero's average.
    /// With 40, a matchup needs about 40 games before its own win rate counts half.
    /// </summary>
    public int PriorGames { get; set; } = 40;

    /// <summary>
    /// Uses your most played heroes from OpenDota as comfort heroes, weighted by how much and how well you play them.
    /// Heroes in <see cref="ComfortHeroes"/> always get the full bonus on top.
    /// </summary>
    public bool UseHeroPool { get; set; } = true;

    /// <summary>
    /// Your Steam id or account id, for the hero pool. Leave empty to take it from Dota 2 when a game starts.
    /// Your Dota profile needs "Expose Public Match Data" turned on for OpenDota to see your games.
    /// </summary>
    public string? SteamId { get; set; }

    /// <summary>How many days of games the hero pool looks at.</summary>
    public int HeroPoolDays { get; set; } = 180;
}

public sealed record DraftRequest
{
    /// <summary>Heroes by id, GSI name, short name or display name.</summary>
    public List<string> Enemies { get; init; } = [];
    public List<string> Allies { get; init; } = [];
    public List<string> Banned { get; init; } = [];

    /// <summary>Your heroes typed on the page. Replaces Draft:ComfortHeroes when not empty; the hero pool still counts.</summary>
    public List<string> ComfortHeroes { get; init; } = [];

    /// <summary>Optional OpenDota role filter: Carry, Support, Nuker, Disabler, Initiator, Durable, Escape, Pusher.</summary>
    public string? Role { get; init; }

    public int Top { get; init; } = 10;
}

public sealed record DraftSuggestion(
    IReadOnlyList<HeroRef> Enemies,
    IReadOnlyList<HeroRef> Allies,
    IReadOnlyList<string> UnknownHeroes,
    IReadOnlyList<PickCandidate> Picks);

public sealed record HeroRef(int Id, string Name, string LocalizedName);

public sealed record PickCandidate(
    HeroRef Hero,
    double Score,
    double CounterScore,
    double StrengthScore,
    bool IsComfort,
    IReadOnlyList<EnemyMatchup> VsEnemies,
    string Reason);

/// <summary>Candidate's win rate against one enemy, relative to the candidate's usual win rate.</summary>
public sealed record EnemyMatchup(string Enemy, int Games, double WinRate, double Advantage);

/// <summary>
/// Ranks heroes to pick against the current draft.
///
/// score = Σ over enemies (shrunk win rate vs enemy − hero's average matchup win rate)
///       + StrengthWeight × (public win rate − 50%)
///       + ComfortBonus × comfort weight (1 for heroes you listed, the hero pool weight for heroes you play, else 0)
///
/// Subtracting the hero's own average isolates "is this hero good against THESE enemies"
/// from "is this hero strong in general", which is scored separately.
/// </summary>
public sealed class PickSuggester(DotaDataRepository data, DraftOptions options, HeroPool? pool = null, Features.FeatureSwitches? features = null)
{
    // The Settings tab's "Hero pool" switch decides when there is one; Draft:UseHeroPool otherwise (tests).
    private bool UsePool => features?.IsOn(Features.Feature.HeroPool) ?? options.UseHeroPool;

    public DraftSuggestion Suggest(DraftRequest request)
    {
        var unknown = new List<string>();
        var enemies = ResolveAll(request.Enemies, unknown);
        var allies = ResolveAll(request.Allies, unknown);
        var banned = ResolveAll(request.Banned, unknown);
        var comfort = ComfortWeights(request, unknown);

        var unavailable = enemies.Concat(allies).Concat(banned).Select(h => h.Id).ToHashSet();

        var picks = data.Heroes
            .Where(h => !unavailable.Contains(h.Id))
            .Where(h => string.IsNullOrWhiteSpace(request.Role) ||
                        h.Roles.Contains(request.Role.Trim(), StringComparer.OrdinalIgnoreCase))
            .Select(h => Score(h, enemies, comfort.GetValueOrDefault(h.Id)))
            .OrderByDescending(c => c.Score)
            .Take(Math.Clamp(request.Top, 1, 50))
            .ToList();

        return new DraftSuggestion(enemies.Select(Ref).ToList(), allies.Select(Ref).ToList(), unknown, picks);
    }

    /// <summary>How <paramref name="hero"/> does against these enemies, using the same numbers as the pick list.</summary>
    public PickCandidate Evaluate(Hero hero, IReadOnlyList<Hero> enemies) => Score(hero, enemies, comfort: 0);

    /// <summary>
    /// Hero id → share of the comfort bonus. Heroes from your OpenDota hero pool get their pool weight.
    /// Heroes you typed in get the full bonus: the page's own list if it sent one, else the list in appsettings.json.
    /// </summary>
    private Dictionary<int, double> ComfortWeights(DraftRequest request, List<string> unknown)
    {
        var weights = new Dictionary<int, double>();
        if (UsePool && pool?.Current is { } profile)
            foreach (var h in profile.Heroes)
                weights[h.HeroId] = h.Weight;

        var typed = request.ComfortHeroes.Count > 0 ? request.ComfortHeroes : options.ComfortHeroes;
        foreach (var h in ResolveAll(typed, unknown))
            weights[h.Id] = Math.Max(1.0, weights.GetValueOrDefault(h.Id));
        return weights;
    }

    private PickCandidate Score(Hero hero, IReadOnlyList<Hero> enemies, double comfort)
    {
        var matchups = data.GetMatchups(hero.Id);
        var average = AverageWinRate(matchups);
        var byEnemy = matchups.GroupBy(m => m.EnemyHeroId).ToDictionary(g => g.Key, g => g.First());

        var vs = enemies.Select(enemy =>
        {
            byEnemy.TryGetValue(enemy.Id, out var m);
            var games = m?.Games ?? 0;
            var wins = m?.Wins ?? 0;
            var shrunk = (wins + options.PriorGames * average) / (games + options.PriorGames);
            return new EnemyMatchup(enemy.LocalizedName, games, games == 0 ? 0 : (double)wins / games, shrunk - average);
        }).ToList();

        var counter = vs.Sum(v => v.Advantage);
        var strength = hero.PubPicks == 0 ? 0 : options.StrengthWeight * (hero.PubWinRate - 0.5);
        var score = counter + strength + options.ComfortBonus * comfort;
        var isComfort = comfort > 0;

        return new PickCandidate(Ref(hero), score, counter, strength, isComfort, vs,
            Explain(vs, strength, isComfort, isComfort && UsePool ? pool?.Get(hero.Id) : null));
    }

    private static double AverageWinRate(IReadOnlyList<Matchup> matchups)
    {
        var games = matchups.Sum(m => m.Games);
        return games == 0 ? 0.5 : (double)matchups.Sum(m => m.Wins) / games;
    }

    private static string Explain(List<EnemyMatchup> vs, double strength, bool isComfort, PoolHero? mine)
    {
        var parts = new List<string>();

        var good = vs.Where(v => v.Advantage >= 0.01).OrderByDescending(v => v.Advantage).Take(2).ToList();
        if (good.Count > 0)
            parts.Add("good vs " + string.Join(", ", good.Select(v => $"{v.Enemy} ({Pct(v.Advantage)})")));

        var bad = vs.Where(v => v.Advantage <= -0.01).OrderBy(v => v.Advantage).FirstOrDefault();
        if (bad is not null)
            parts.Add($"weak vs {bad.Enemy} ({Pct(bad.Advantage)})");

        if (Math.Abs(strength) >= 0.005)
            parts.Add(strength > 0 ? "strong in the current patch" : "below average this patch");

        if (mine is not null)
            parts.Add($"your hero: {mine.Games} games, {mine.WinRate * 100:0}% won");
        else if (isComfort)
            parts.Add("one of your heroes");

        return parts.Count == 0 ? "no strong signal either way" : string.Join("; ", parts);
    }

    private static string Pct(double value) => $"{(value >= 0 ? "+" : "")}{value * 100:0.0}%";

    private List<Hero> ResolveAll(IEnumerable<string> names, List<string> unknown)
    {
        var heroes = new List<Hero>();
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            var hero = data.Resolve(name);
            if (hero is null) unknown.Add(name);
            else if (heroes.All(h => h.Id != hero.Id)) heroes.Add(hero);
        }
        return heroes;
    }

    private static HeroRef Ref(Hero h) => new(h.Id, h.Name, h.LocalizedName);
}
