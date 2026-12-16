namespace Dota2Assistant.Core.Detection;

/// <summary>What the overlay saw: the selected enemy hero and the items in its inventory (keys like "blink").</summary>
public sealed record EnemyItemReading(int HeroId, IReadOnlyList<string> Items);

/// <summary>
/// Reads an enemy's items from the bottom of the Dota screen. When you click an enemy hero, the HUD at the bottom shows
/// its abilities and its inventory, which is the only place a player can see enemy items.
///
/// 1. Which hero is selected: the HUD shows a live 3D portrait, which can't be compared with a picture, so the
///    abilities identify the hero instead. Two or more ability icons of the same enemy in one row = that enemy.
/// 2. Its items: item icons searched to the right of the abilities, where Dota puts the inventory, the backpack
///    and the neutral item.
///
/// Nothing depends on exact HUD positions: icons are searched in an area at a few sizes, so other resolutions and
/// HUD scales work too. Give it the bottom of the game window, full width, <see cref="StripHeight"/> pixels high.
/// </summary>
public sealed class EnemyItemReader
{
    // Sizes measured relative to a 1440-pixel high window; the HUD scales with the height.
    const double RefHeight = 1440;
    // Ability icons are square; Dota draws them about 75 to 100 pixels at 1440p depending on the HUD.
    // Steps of 4 pixels: a size more than ~3% off lowers the score noticeably.
    static readonly double[] AbilitySizes = [.. Enumerable.Range(0, 9).Select(i => 72.0 + i * 4)];
    // Item icons are 88:64. The backpack ones are smaller.
    static readonly double[] ItemHeights = [.. Enumerable.Range(0, 11).Select(i => 40.0 + i * 3)];
    const double ItemAspect = 88.0 / 64;

    readonly IconSearch _abilities = new();
    readonly IconSearch _items = new();
    readonly Dictionary<int, int> _abilityHero = [];   // ability template → hero id
    readonly Dictionary<int, string> _itemKey = [];    // item template → item key

    public int AbilityCount => _abilities.Count;
    public int ItemCount => _items.Count;

    /// <summary>The bottom part of the window to capture: the HUD with abilities and items.</summary>
    public static int StripHeight(int windowHeight) => (int)Math.Ceiling(300 * windowHeight / RefHeight);

    /// <summary>Adds an ability icon of an enemy. Returns false for a flat picture, which is skipped.</summary>
    public bool AddAbility(int heroId, PixelImage icon)
    {
        var index = _abilities.Add(icon);
        if (index >= 0) _abilityHero[index] = heroId;
        return index >= 0;
    }

    /// <summary>Adds an item icon. Returns false for a flat picture, which is skipped.</summary>
    public bool AddItem(string key, PixelImage icon)
    {
        var index = _items.Add(icon);
        if (index >= 0) _itemKey[index] = key;
        return index >= 0;
    }

    /// <summary>The selected enemy and its items, or null when no enemy hero is selected.</summary>
    /// <param name="strip">The bottom of the game window, full width.</param>
    /// <param name="windowHeight">Height of the whole game window, which sets the HUD size.</param>
    /// <param name="readItemsOf">
    /// Whether to read this enemy's items now. Finding the hero takes about a quarter of a second, the items about a
    /// second (there are a few hundred item pictures), so the caller can skip an enemy whose items it read a moment ago.
    /// Skipped = a reading with no items.
    /// </param>
    public EnemyItemReading? Read(PixelImage strip, int windowHeight, Func<int, bool>? readItemsOf = null)
    {
        if (_abilities.Count == 0) return null;
        var scale = windowHeight / RefHeight;
        var sums = new IconSearch.Integral(strip);

        // The ability panel sits in the middle of the bottom HUD.
        var middle = (strip.Width * 0.25, 0.0, strip.Width * 0.5, (double)strip.Height);
        var abilityHits = _abilities.Find(sums, middle, AbilitySizes.Select(s => (s * scale, s * scale)), minScore: 0.82f);
        if (FindHero(abilityHits) is not { } hero) return null;
        if (readItemsOf?.Invoke(hero.HeroId) == false) return new EnemyItemReading(hero.HeroId, []);

        // The inventory is to the right of the abilities, about as high as the ability row, plus the backpack below.
        var row = hero.Row;
        var size = row.Average(h => h.Height);
        var right = row.Max(h => h.Right);
        var top = row.Min(h => h.Y);
        var area = (right, top - size, size * 5.5, size * 3.0);
        var itemSizes = ItemHeights.Select(h => h * scale).Where(h => h <= size * 0.95).Select(h => (h * ItemAspect, h));
        var items = _items.Find(sums, area, itemSizes, minScore: 0.84f)
            .Select(h => _itemKey[h.Template])
            .Distinct()
            .ToList();

        return new EnemyItemReading(hero.HeroId, items);
    }

    /// <summary>
    /// The hero with the most ability icons in one row: at least two different abilities, the same size (±15%) and
    /// the same height (± a third of an icon). One icon alone could be a lookalike elsewhere on screen.
    /// </summary>
    (int HeroId, List<IconHit> Row)? FindHero(List<IconHit> hits)
    {
        (int HeroId, List<IconHit> Row)? best = null;
        foreach (var group in hits.GroupBy(h => _abilityHero[h.Template]))
            foreach (var anchor in group)
            {
                var row = group.Where(h => Math.Abs(h.Height - anchor.Height) <= anchor.Height * 0.15
                                        && Math.Abs(h.Y - anchor.Y) <= anchor.Height / 3)
                               .DistinctBy(h => h.Template)
                               .ToList();
                if (row.Count >= 2 && (best is null || row.Count > best.Value.Row.Count))
                    best = (group.Key, row);
            }
        return best;
    }
}
