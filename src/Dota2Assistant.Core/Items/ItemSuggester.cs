using Dota2Assistant.Core.Data;

namespace Dota2Assistant.Core.Items;

public enum GameStage { Start, Early, Mid, Late }

public sealed record ItemRequest
{
    /// <summary>Your hero: GSI name, short name, display name or id.</summary>
    public string Hero { get; init; } = "";

    /// <summary>In-game clock in seconds (negative before the horn).</summary>
    public int GameTime { get; init; }

    public int Gold { get; init; }

    /// <summary>Items you already have, as GSI names (item_blink) or keys (blink).</summary>
    public List<string> OwnedItems { get; init; } = [];

    /// <summary>Enemy heroes, any name form.</summary>
    public List<string> Enemies { get; init; } = [];

    /// <summary>Enemy items seen on screen by the overlay. They add threats like the heroes do (Blink → escapes).</summary>
    public List<EnemyItem> EnemyItems { get; init; } = [];

    public int Top { get; init; } = 6;
}

public sealed record ItemSuggestions(
    string Hero,
    GameStage Stage,
    int Gold,
    IReadOnlyList<EnemyThreatInfo> EnemyThreats,
    IReadOnlyList<ItemSuggestion> Items);

public sealed record EnemyThreatInfo(string Enemy, IReadOnlyList<string> Threats);

public sealed record ItemSuggestion(
    string Key,
    string Name,
    int Cost,
    int RemainingCost,
    bool CanAfford,
    double Score,
    IReadOnlyList<string> Reasons);

/// <summary>
/// Suggests what to buy next. Two sources, added together:
///  1. Popular: what players buy on this hero in the current and next game stage (OpenDota item popularity).
///  2. Counter: items that answer what the enemy heroes do (EnemyThreats + ItemRules). Counter items the
///     hero rarely buys get less weight, unless they suit any hero (BKB, Dust, Ghost Scepter...).
/// Items you own, and the components of items you own, are never suggested.
/// </summary>
public sealed class ItemSuggester(DotaDataRepository data)
{
    private const double PopularWeight = 0.6;
    private const double NextStageWeight = 0.6;
    private const double CounterWeight = 0.3;
    private const int MaxEnemiesPerThreat = 3;

    private static readonly HashSet<string> NeverSuggest = ["tpscroll", "ward_observer", "ward_dispenser"];

    public ItemSuggestions? Suggest(ItemRequest request)
    {
        var hero = int.TryParse(request.Hero, out var id) ? data.GetHero(id) : data.FindHero(request.Hero);
        if (hero is null)
            return null;

        var stage = StageAt(request.GameTime);
        var owned = OwnedWithComponents(request.OwnedItems);
        var build = data.GetItemBuild(hero.Id) ?? new ItemBuild();
        var popularity = PopularityShares(build);
        var candidates = new Dictionary<int, Candidate>();

        // 1. Popular items for this hero, now and in the next stage.
        AddPopular(candidates, Stage(build, stage), 1.0, $"popular {stage.ToString().ToLowerInvariant()} item on {hero.LocalizedName}");
        if (stage != GameStage.Late)
        {
            var next = stage + 1;
            AddPopular(candidates, Stage(build, next), NextStageWeight, $"popular {next.ToString().ToLowerInvariant()} item on {hero.LocalizedName}");
        }

        // 2. Answers to what the enemies do.
        var enemies = request.Enemies
            .Select(e => int.TryParse(e, out var eid) ? data.GetHero(eid) : data.FindHero(e))
            .OfType<Hero>()
            .DistinctBy(e => e.Id)
            .ToList();

        // Seen enemy items, as (enemy, item name, threat). An item of an enemy not in the draft still counts.
        var itemThreats = request.EnemyItems
            .Select(i => (Hero: int.TryParse(i.Enemy, out var hid) ? data.GetHero(hid) : data.FindHero(i.Enemy), Item: data.FindItem(i.ItemKey)))
            .Where(x => x.Hero is not null && x.Item is not null)
            .SelectMany(x => EnemyItemThreats.For(x.Item!.Key).Select(t => (Hero: x.Hero!, Item: x.Item!.DisplayName, Threat: t)))
            .ToList();
        foreach (var extra in itemThreats.Select(x => x.Hero).Where(h => enemies.All(e => e.Id != h.Id)).DistinctBy(h => h.Id))
            enemies.Add(extra);

        var threatInfo = enemies
            .Select(e => new EnemyThreatInfo(e.LocalizedName, EnemyThreats.For(e.Name).Select(ItemRules.Describe)
                .Concat(itemThreats.Where(x => x.Hero.Id == e.Id).Select(x => $"{ItemRules.Describe(x.Threat)} ({x.Item})"))
                .Distinct().ToList()))
            .ToList();

        // An enemy's item adds its threat like one more enemy would (the strength is still capped at MaxEnemiesPerThreat).
        var enemiesByThreat = enemies
            .SelectMany(e => EnemyThreats.For(e.Name).Select(t => (Threat: t, Enemy: e.LocalizedName)))
            .Concat(itemThreats.Select(x => (x.Threat, Enemy: $"{x.Hero.LocalizedName}'s {x.Item}")))
            .GroupBy(x => x.Threat, x => x.Enemy);

        foreach (var group in enemiesByThreat)
        {
            var names = group.ToList();
            var strength = Math.Min(names.Count, MaxEnemiesPerThreat);
            foreach (var answer in ItemRules.Answers.GetValueOrDefault(group.Key) ?? [])
            {
                if (data.FindItem(answer.ItemKey) is not { } item)
                    continue;

                var fit = answer.AnyHero ? 1.0 : 0.4 + 0.6 * popularity.GetValueOrDefault(item.Id);
                var c = Get(candidates, item);
                c.Score += CounterWeight * answer.Weight * strength * fit;
                foreach (var name in names)
                    c.CounterHits.Add((name, ItemRules.Describe(group.Key)));
            }
        }

        var usedAsComponent = data.Data.Items.SelectMany(i => i.Components).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = candidates.Values
            .Where(c => !owned.Contains(c.Item.Key))
            .Where(c => c.Item.Cost > 0 && !NeverSuggest.Contains(c.Item.Key))
            // Consumables only at the start, or when they are a counter (Dust, Sentries).
            .Where(c => !c.Item.IsConsumable || stage == GameStage.Start || c.IsCounter)
            // Plain components (Ogre Axe, Broadsword...) only at the start; later suggest what they build into.
            .Where(c => stage == GameStage.Start || c.IsCounter || !IsPart(c.Item, usedAsComponent))
            .OrderByDescending(c => c.Score)
            .Take(Math.Clamp(request.Top, 1, 20))
            .Select(c =>
            {
                var remaining = RemainingCost(c.Item, request.OwnedItems);
                return new ItemSuggestion(c.Item.Key, c.Item.DisplayName, c.Item.Cost, remaining,
                    remaining <= request.Gold, Math.Round(c.Score, 4), c.Reasons());
            })
            .ToList();

        return new ItemSuggestions(hero.LocalizedName, stage, request.Gold, threatInfo, items);
    }

    public static GameStage StageAt(int gameTimeSeconds) => gameTimeSeconds switch
    {
        < 0 => GameStage.Start,
        < 10 * 60 => GameStage.Early,
        < 25 * 60 => GameStage.Mid,
        _ => GameStage.Late,
    };

    private static List<ItemCount> Stage(ItemBuild build, GameStage stage) => stage switch
    {
        GameStage.Start => build.Start,
        GameStage.Early => build.Early,
        GameStage.Mid => build.Mid,
        _ => build.Late,
    };

    private void AddPopular(Dictionary<int, Candidate> candidates, List<ItemCount> items, double stageWeight, string reason)
    {
        var max = items.Count == 0 ? 0 : items.Max(i => i.Count);
        foreach (var i in items)
        {
            if (data.GetItem(i.ItemId) is not { } item)
                continue;

            var score = PopularWeight * stageWeight * i.Count / max;
            var c = Get(candidates, item);
            c.Score += score;
            if (score > c.BestPopularScore)
            {
                c.BestPopularScore = score;
                c.PopularReason = reason;
            }
        }
    }

    private static Candidate Get(Dictionary<int, Candidate> candidates, Item item)
    {
        if (!candidates.TryGetValue(item.Id, out var c))
            candidates[item.Id] = c = new Candidate(item);
        return c;
    }

    // A basic, cheap item that mostly exists to be built into something else.
    // Blink Dagger and Reaver are basic too, but cost more and are bought for their own sake.
    private static bool IsPart(Item item, HashSet<string> usedAsComponent) =>
        item.Components.Length == 0 && item.Cost < 2000 && usedAsComponent.Contains(item.Key);

    /// <summary>For each item, its highest share of purchases in any stage (0..1, relative to the most bought item).</summary>
    private static Dictionary<int, double> PopularityShares(ItemBuild build)
    {
        var shares = new Dictionary<int, double>();
        foreach (var stage in new[] { build.Start, build.Early, build.Mid, build.Late })
        {
            if (stage.Count == 0) continue;
            double max = stage.Max(i => i.Count);
            foreach (var i in stage)
                shares[i.ItemId] = Math.Max(shares.GetValueOrDefault(i.ItemId), i.Count / max);
        }
        return shares;
    }

    /// <summary>Owned item keys plus, recursively, everything they were built from.</summary>
    private HashSet<string> OwnedWithComponents(IEnumerable<string> ownedNames)
    {
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(ownedNames.Select(Key).Where(k => k is not "" and not ItemStateEmpty));
        while (queue.TryDequeue(out var key))
        {
            if (!owned.Add(key)) continue;
            foreach (var component in data.FindItem(key)?.Components ?? [])
                queue.Enqueue(component);
        }
        return owned;
    }

    private const string ItemStateEmpty = "empty";

    /// <summary>Cost minus the direct components you already hold.</summary>
    private int RemainingCost(Item item, IEnumerable<string> ownedNames)
    {
        var holding = ownedNames.Select(Key).GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count());
        var remaining = item.Cost;
        foreach (var component in item.Components)
        {
            if (holding.GetValueOrDefault(component) > 0)
            {
                holding[component]--;
                remaining -= data.FindItem(component)?.Cost ?? 0;
            }
        }
        return Math.Max(remaining, 0);
    }

    private static string Key(string name) =>
        name.StartsWith("item_", StringComparison.OrdinalIgnoreCase) ? name[5..] : name;

    private sealed class Candidate(Item item)
    {
        public Item Item { get; } = item;
        public double Score { get; set; }
        public double BestPopularScore { get; set; }
        public string? PopularReason { get; set; }
        public List<(string Enemy, string Threat)> CounterHits { get; } = [];
        public bool IsCounter => CounterHits.Count > 0;

        // "vs Riki (silences), Lion (magic damage, disables)" then "popular mid item on Axe"
        public List<string> Reasons()
        {
            var reasons = new List<string>();
            if (IsCounter)
            {
                var perEnemy = CounterHits
                    .GroupBy(h => h.Enemy)
                    .Select(g => $"{g.Key} ({string.Join(", ", g.Select(h => h.Threat).Distinct())})");
                reasons.Add("vs " + string.Join(", ", perEnemy));
            }
            if (PopularReason is not null)
                reasons.Add(PopularReason);
            return reasons;
        }
    }
}
