using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Data;

/// <summary>Converts raw OpenDota responses into our <see cref="DotaData"/> model.</summary>
public static class DotaDataMapper
{
    public static Hero ToHero(OdHeroStats h) => new()
    {
        Id = h.Id,
        Name = h.Name,
        LocalizedName = h.LocalizedName,
        PrimaryAttr = h.PrimaryAttr,
        AttackType = h.AttackType,
        Roles = h.Roles,
        PubPicks = h.PubPick,
        PubWins = h.PubWin,
        ProPicks = h.ProPick,
        ProWins = h.ProWin,
        ProBans = h.ProBan,
    };

    public static List<Item> ToItems(Dictionary<string, OdItem> items) =>
        items.Where(kv => kv.Value.Id > 0)
             .Select(kv => new Item
             {
                 Id = kv.Value.Id,
                 Key = kv.Key,
                 DisplayName = kv.Value.Dname ?? kv.Key,
                 Cost = kv.Value.Cost ?? 0,
                 Qual = kv.Value.Qual,
                 // OpenDota lists recipes as empty strings; drop them.
                 Components = (kv.Value.Components ?? []).Where(c => !string.IsNullOrEmpty(c)).ToArray(),
             })
             .OrderBy(i => i.Id)
             .ToList();

    public static List<Matchup> ToMatchups(IEnumerable<OdMatchup> matchups) =>
        matchups.Select(m => new Matchup(m.HeroId, m.GamesPlayed, m.Wins))
                .OrderByDescending(m => m.Games)
                .ToList();

    public static ItemBuild ToItemBuild(OdItemPopularity p) => new()
    {
        Start = Ranked(p.StartGameItems),
        Early = Ranked(p.EarlyGameItems),
        Mid = Ranked(p.MidGameItems),
        Late = Ranked(p.LateGameItems),
    };

    private static List<ItemCount> Ranked(Dictionary<string, int> counts) =>
        counts.Where(kv => int.TryParse(kv.Key, out _))
              .Select(kv => new ItemCount(int.Parse(kv.Key), kv.Value))
              .OrderByDescending(i => i.Count)
              .ToList();
}
