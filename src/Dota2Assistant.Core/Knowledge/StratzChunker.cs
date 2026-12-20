using System.Globalization;
using System.Text;
using Dota2Assistant.Core.Stratz;

namespace Dota2Assistant.Core.Knowledge;

/// <summary>
/// Turns STRATZ numbers into short text notes for the index: two per hero, one for the whole game ("vs") and one for
/// the laning stage ("lane").
///
/// Why text and not a table: the model reads text, and the embedding model needs text to place the note near the
/// questions it answers ("who counters Phantom Lancer?"). Embeddings capture what a note is about (heroes, lane,
/// counters) well, but not numbers, so the numbers stay inside the text for the model to read, and we filter by hero
/// before searching (see <see cref="KnowledgeStore.Search"/>).
/// </summary>
public static class StratzChunker
{
    public const string Source = "stratz";

    /// <summary>Pairs with fewer games are left out: a 60% win rate over 30 games is mostly luck.</summary>
    public const int MinVsGames = 100;
    public const int MinLaneGames = 50;

    /// <summary>How many best and worst matchups each note lists.</summary>
    public const int ListSize = 8;

    /// <param name="heroName">Hero id to its name ("Anti-Mage"). Heroes without a name are skipped.</param>
    public static IEnumerable<KnowledgeChunk> Chunks(IEnumerable<StratzHeroStats> stats, string? bracket, Func<int, string?> heroName)
    {
        var where = $"STRATZ public games, {StratzOptions.Describe(bracket)}";
        var key = bracket ?? "ALL";
        foreach (var s in stats)
        {
            if (heroName(s.HeroId) is not { } name) continue;
            if (VsNote(s, name, where, heroName) is { } vs)
                yield return new KnowledgeChunk($"{Source}:{key}:{s.HeroId}:vs", Source, s.HeroId, $"{name} matchups ({where})", vs);
            if (LaneNote(s, name, where, heroName) is { } lane)
                yield return new KnowledgeChunk($"{Source}:{key}:{s.HeroId}:lane", Source, s.HeroId, $"{name} laning ({where})", lane);
        }
    }

    /// <summary>
    /// "Axe against enemy heroes (...): Axe wins 51.2% of 40,210 games. Best against: ... Worst against: ...".
    /// Advantage = win rate against that enemy minus the hero's usual win rate, so a hero that wins a lot everywhere
    /// doesn't look good against everyone.
    /// </summary>
    public static string? VsNote(StratzHeroStats s, string name, string where, Func<int, string?> heroName)
    {
        var rows = s.Vs.Where(v => v.Games >= MinVsGames && heroName(v.EnemyHeroId) is not null).ToList();
        if (rows.Count == 0) return null;

        // Each game has five enemies, so every game is counted five times in these rows. The ratio is still right.
        double games = rows.Sum(r => r.Games), wins = rows.Sum(r => r.Wins);
        var baseRate = wins / games;
        var ranked = rows.OrderByDescending(r => r.WinRate).ToList();

        var sb = new StringBuilder();
        sb.Append($"{name} against enemy heroes ({where}). {name} wins {Pct(baseRate)} of games overall ({N(games / 5)} games). ");
        sb.Append($"{name} is strongest against: {List(ranked.Take(ListSize), baseRate, heroName)}. ");
        sb.Append($"{name} is weakest against (these heroes counter {name}): {List(Enumerable.Reverse(ranked).Take(ListSize), baseRate, heroName)}.");
        return sb.ToString();
    }

    /// <summary>"Axe laning (...): wins the lane most often against ..., loses the lane most often to ...".</summary>
    public static string? LaneNote(StratzHeroStats s, string name, string where, Func<int, string?> heroName)
    {
        var rows = s.Lanes.Where(l => l.Games >= MinLaneGames && heroName(l.EnemyHeroId) is not null).ToList();
        if (rows.Count == 0) return null;

        double games = rows.Sum(r => r.Games), won = rows.Sum(r => r.Wins), lost = rows.Sum(r => r.Losses);
        var sb = new StringBuilder();
        sb.Append($"{name} in the laning stage, against the enemy hero in the same lane ({where}). ");
        sb.Append($"{name} wins {Pct(won / games)} of lanes and loses {Pct(lost / games)}. ");
        sb.Append($"{name} wins the lane most often against: {Lanes(rows.OrderByDescending(r => r.WinRate - r.LossRate).Take(ListSize), true, heroName)}. ");
        sb.Append($"{name} loses the lane most often to: {Lanes(rows.OrderByDescending(r => r.LossRate - r.WinRate).Take(ListSize), false, heroName)}.");
        return sb.ToString();
    }

    private static string List(IEnumerable<StratzVs> rows, double baseRate, Func<int, string?> heroName) =>
        string.Join(", ", rows.Select(r =>
            $"{heroName(r.EnemyHeroId)} {Pct(r.WinRate)} ({Signed(r.WinRate - baseRate)}, {N(r.Games)} games)"));

    private static string Lanes(IEnumerable<StratzLane> rows, bool wins, Func<int, string?> heroName) =>
        string.Join(", ", rows.Select(r =>
            $"{heroName(r.EnemyHeroId)} ({(wins ? "won" : "lost")} {Pct(wins ? r.WinRate : r.LossRate)} of {N(r.Games)} lanes)"));

    private static string Pct(double rate) => (rate * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string Signed(double diff) =>
        (diff >= 0 ? "+" : "") + (diff * 100).ToString("0.0", CultureInfo.InvariantCulture) + " pts";

    private static string N(double n) => Math.Round(n).ToString("N0", CultureInfo.InvariantCulture);
}
