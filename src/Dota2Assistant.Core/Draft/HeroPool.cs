using System.Text;
using System.Text.Json;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Draft;

/// <summary>One hero you play, with your own record on it.</summary>
/// <param name="Weight">
/// How much of the comfort bonus this hero gets in pick suggestions: about 1 for a hero you play a lot and win with,
/// less for a few games or a poor record, more (up to 1.5) for a hero you clearly win on.
/// </param>
public sealed record PoolHero(int HeroId, string Name, string LocalizedName, string[] Roles,
    int Games, int Wins, DateTimeOffset LastPlayed, double Weight)
{
    public double WinRate => Games == 0 ? 0 : (double)Wins / Games;
}

/// <summary>Your hero pool from OpenDota: the heroes you play most and how you do on them.</summary>
/// <param name="AccountId">Steam account id (the short one, as in your Dotabuff or OpenDota link).</param>
/// <param name="Days">How far back the games go.</param>
/// <param name="TotalGames">All games in that window, including heroes too rarely played to be in the pool.</param>
public sealed record HeroProfile(long AccountId, DateTimeOffset UpdatedAt, int Days, int TotalGames, IReadOnlyList<PoolHero> Heroes);

/// <summary>
/// Builds and keeps your hero pool. The pick suggester uses it as automatic comfort heroes, so heroes you actually play
/// and win with rank a little higher, without typing a list into appsettings.json.
/// Saved to %LOCALAPPDATA%\Dota2Assistant\hero-pool.json so it's there at once after a restart.
/// </summary>
public sealed class HeroPool(string path)
{
    /// <summary>Converts a 64-bit Steam id (what GSI sends) to the 32-bit account id that OpenDota uses.</summary>
    public const long SteamId64Base = 76561197960265728;

    // Shrinks win rates with few games toward 50%: 10 games at 70% is mostly luck, 100 games at 60% is not.
    private const int PriorGames = 10;
    // Games for full confidence that you can play the hero.
    private const int FullConfidenceGames = 30;
    // A hero needs this many games to count as yours.
    public const int MinGames = 5;
    public const int MaxHeroes = 15;
    // Heroes not played for this long count half: you may be rusty on them.
    private static readonly TimeSpan Rusty = TimeSpan.FromDays(90);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile HeroProfile? _current;
    private volatile Dictionary<int, PoolHero> _byId = [];

    public string Path { get; } = path;

    public static string DefaultPath() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant", "hero-pool.json");

    /// <summary>The pool, or null until it has been loaded or fetched once.</summary>
    public HeroProfile? Current => _current;

    /// <summary>Your record on this hero, or null when it isn't in your pool.</summary>
    public PoolHero? Get(int heroId) => _byId.GetValueOrDefault(heroId);

    /// <summary>
    /// Reads "76561198012345678" (Steam id 64, as GSI sends it) or "52079950" (account id) and returns the account id.
    /// </summary>
    public static long? ToAccountId(string? steamId)
    {
        if (!long.TryParse(steamId?.Trim(), out var id) || id <= 0) return null;
        return id >= SteamId64Base ? id - SteamId64Base : id;
    }

    /// <summary>
    /// Turns OpenDota's per-hero records into a pool. The weight is a mix of how often and how well you play the hero:
    /// confidence (games / 30, at most 1) × quality (shrunk win rate, 50% → 0.5, 60% → 1.0, 70% → 1.5), halved when rusty.
    /// </summary>
    public static HeroProfile Build(long accountId, IEnumerable<OdPlayerHero> records, Func<int, Hero?> heroById,
        DateTimeOffset now, int days)
    {
        var all = records.Where(r => r.Games > 0).ToList();
        var heroes = new List<PoolHero>();
        foreach (var r in all.Where(r => r.Games >= MinGames))
        {
            if (heroById(r.HeroId) is not { } hero) continue;

            var shrunk = (r.Win + PriorGames * 0.5) / (r.Games + PriorGames);
            var confidence = Math.Min(1.0, (double)r.Games / FullConfidenceGames);
            var quality = Math.Clamp(0.5 + (shrunk - 0.5) * 5, 0.25, 1.5);
            var lastPlayed = DateTimeOffset.FromUnixTimeSeconds(r.LastPlayed);
            var recency = now - lastPlayed > Rusty ? 0.5 : 1.0;

            heroes.Add(new PoolHero(hero.Id, hero.Name, hero.LocalizedName, hero.Roles, r.Games, r.Win, lastPlayed,
                Math.Round(confidence * quality * recency, 3)));
        }

        var top = heroes.OrderByDescending(h => h.Weight).ThenByDescending(h => h.Games).Take(MaxHeroes).ToList();
        return new HeroProfile(accountId, now, days, all.Sum(r => r.Games), top);
    }

    /// <summary>Uses this pool from now on and saves it.</summary>
    public async Task SetAsync(HeroProfile profile, CancellationToken ct)
    {
        Use(profile);
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            // Write to a temp file first, so a crash never leaves half a file.
            var temp = Path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(profile, Json), ct);
            File.Move(temp, Path, overwrite: true);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Loads the saved pool, if there is one. A damaged file is ignored; the pool is fetched again.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(Path)) return;
        try
        {
            if (JsonSerializer.Deserialize<HeroProfile>(await File.ReadAllTextAsync(Path, ct), Json) is { } profile)
                Use(profile);
        }
        catch (JsonException) { }
    }

    private void Use(HeroProfile profile)
    {
        _byId = profile.Heroes.ToDictionary(h => h.HeroId);
        _current = profile;
    }
}

/// <summary>The coach's summary of your hero pool: what you're good at, by role, and where the pool is thin.</summary>
public static class HeroPoolPrompts
{
    public const string System = """
        You are a Dota 2 coach looking at one player's hero pool: their most played heroes with games, win rate and roles.
        Summarize in 4 short bullet points, plain text, each starting with "- ":
        1) which roles and play styles they are strongest at, with the heroes that show it,
        2) heroes to play more (good win rate) and heroes to rethink (many games, poor win rate),
        3) a gap in the pool (a role or style with no strong hero) and 1-2 heroes that would fill it, similar to what they play well,
        4) one habit to work on, inferred from the pool.
        Only quote numbers given in the facts. A win rate from under 15 games is a weak signal; say so if you rely on it.
        """;

    /// <summary>The pool as plain lines for the model.</summary>
    public static string ForProfile(HeroProfile profile, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"My last {profile.Days} days: {profile.TotalGames} games. My most played heroes:");
        foreach (var h in profile.Heroes.OrderByDescending(h => h.Games))
        {
            var ago = (int)(now - h.LastPlayed).TotalDays;
            sb.AppendLine($"- {h.LocalizedName} ({string.Join(", ", h.Roles)}): {h.Games} games, {h.WinRate * 100:0}% won, " +
                          $"last played {(ago <= 1 ? "recently" : $"{ago} days ago")}");
        }
        var roles = profile.Heroes.SelectMany(h => h.Roles.Select(r => (Role: r, h.Games)))
            .GroupBy(x => x.Role).OrderByDescending(g => g.Sum(x => x.Games))
            .Select(g => $"{g.Key} {g.Sum(x => x.Games)}");
        sb.AppendLine("Games by role tag (a hero has several tags): " + string.Join(", ", roles));
        sb.AppendLine();
        sb.Append("What am I good at, and what should I add to my hero pool?");
        return sb.ToString();
    }
}
