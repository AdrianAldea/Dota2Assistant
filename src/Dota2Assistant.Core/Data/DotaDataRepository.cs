using System.Collections.Frozen;

namespace Dota2Assistant.Core.Data;

/// <summary>
/// In-memory, read-optimized view of the current <see cref="DotaData"/>.
/// Replaced atomically when new data arrives, so readers never see a half-updated state.
/// </summary>
public sealed class DotaDataRepository
{
    private volatile Snapshot _snapshot = new(DotaData.Empty);

    public DotaData Data => _snapshot.Data;
    public bool IsLoaded => _snapshot.Data.Heroes.Count > 0;

    public void Replace(DotaData data) => _snapshot = new Snapshot(data);

    public IReadOnlyList<Hero> Heroes => _snapshot.Data.Heroes;

    public Hero? GetHero(int id) => _snapshot.HeroesById.GetValueOrDefault(id);

    /// <summary>Accepts the GSI name (npc_dota_hero_axe), the short name (axe) or the display name (Axe).</summary>
    public Hero? FindHero(string name) => _snapshot.HeroesByName.GetValueOrDefault(name.Trim());

    public Item? GetItem(int id) => _snapshot.ItemsById.GetValueOrDefault(id);

    /// <summary>Accepts the GSI name (item_blink), the key (blink) or the display name (Blink Dagger).</summary>
    public Item? FindItem(string name) => _snapshot.ItemsByName.GetValueOrDefault(name.Trim());

    public IReadOnlyList<Matchup> GetMatchups(int heroId) =>
        _snapshot.Data.Matchups.GetValueOrDefault(heroId) ?? [];

    public ItemBuild? GetItemBuild(int heroId) => _snapshot.Data.ItemBuilds.GetValueOrDefault(heroId);

    /// <summary>A hero by id ("2") or any name form. Null when unknown or empty.</summary>
    public Hero? Resolve(string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        return int.TryParse(idOrName, out var id) ? GetHero(id) : FindHero(idOrName);
    }

    /// <summary>A hero's abilities with Dota's descriptions, or empty when they haven't been downloaded yet.</summary>
    public IReadOnlyList<AbilityInfo> GetAbilities(Hero hero) =>
        _snapshot.Data.HeroAbilities.GetValueOrDefault(hero.Name) ?? [];

    /// <summary>One ability by its internal name (legion_commander_duel), as GSI sends it. Null when unknown.</summary>
    public AbilityInfo? FindAbility(string key) => _snapshot.AbilitiesByKey.GetValueOrDefault(key);

    private sealed class Snapshot
    {
        public Snapshot(DotaData data)
        {
            Data = data;
            HeroesById = data.Heroes.ToFrozenDictionary(h => h.Id);
            ItemsById = data.Items.GroupBy(i => i.Id).ToFrozenDictionary(g => g.Key, g => g.First());

            var heroNames = new Dictionary<string, Hero>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in data.Heroes)
            {
                heroNames.TryAdd(h.Name, h);
                heroNames.TryAdd(h.Name.Replace("npc_dota_hero_", ""), h);
                heroNames.TryAdd(h.LocalizedName, h);
            }
            HeroesByName = heroNames.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

            var itemNames = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in data.Items)
            {
                itemNames.TryAdd(i.GsiName, i);
                itemNames.TryAdd(i.Key, i);
                itemNames.TryAdd(i.DisplayName, i);
            }
            ItemsByName = itemNames.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

            var abilities = new Dictionary<string, AbilityInfo>(StringComparer.Ordinal);
            foreach (var a in data.HeroAbilities.Values.SelectMany(list => list))
                abilities.TryAdd(a.Key, a);
            AbilitiesByKey = abilities.ToFrozenDictionary(StringComparer.Ordinal);
        }

        public DotaData Data { get; }
        public FrozenDictionary<int, Hero> HeroesById { get; }
        public FrozenDictionary<string, Hero> HeroesByName { get; }
        public FrozenDictionary<int, Item> ItemsById { get; }
        public FrozenDictionary<string, Item> ItemsByName { get; }
        public FrozenDictionary<string, AbilityInfo> AbilitiesByKey { get; }
    }
}
