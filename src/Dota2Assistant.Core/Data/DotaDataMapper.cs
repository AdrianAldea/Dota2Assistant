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

    /// <summary>Longest ability description kept: enough for what the ability does, short enough for a small model's prompt.</summary>
    public const int MaxDescriptionLength = 300;

    /// <summary>
    /// Joins each hero's ability list with the ability texts. Hidden placeholders and abilities without a name are dropped.
    /// The last real ability is the ultimate: Dota puts it in the last slot (Legion Commander: ..., Duel).
    /// </summary>
    public static Dictionary<string, List<AbilityInfo>> ToHeroAbilities(
        Dictionary<string, OpenDota.OdHeroAbilities> heroes, Dictionary<string, OpenDota.OdAbility> abilities)
    {
        var result = new Dictionary<string, List<AbilityInfo>>();
        foreach (var (hero, entry) in heroes)
        {
            var known = entry.Abilities
                .Where(a => !a.Contains("hidden", StringComparison.Ordinal) && !a.Contains("empty", StringComparison.Ordinal))
                .Select(a => (Key: a, Info: abilities.GetValueOrDefault(a)))
                .Where(a => !string.IsNullOrWhiteSpace(a.Info?.Dname))
                .ToList();
            result[hero] = known
                .Select((a, i) => new AbilityInfo(a.Key, a.Info!.Dname!.Trim(), ShortDescription(a.Info.Desc), i == known.Count - 1))
                .ToList();
        }
        return result;
    }

    /// <summary>Joins lines and spaces, then cuts at the last full sentence that fits in <see cref="MaxDescriptionLength"/>.</summary>
    public static string ShortDescription(string? text)
    {
        var clean = string.Join(" ", (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length <= MaxDescriptionLength) return clean;
        var cut = clean[..MaxDescriptionLength];
        var end = cut.LastIndexOf(". ", StringComparison.Ordinal);
        return end > 40 ? cut[..(end + 1)] : cut.TrimEnd() + "…";
    }
}
