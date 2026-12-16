using System.Globalization;
using System.Text.Json;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Coach;

/// <summary>Which player of a match to review: by Steam id when Dota sent it, else by hero.</summary>
/// <param name="SteamId">64-bit Steam id as GSI sends it (7656119...), or null.</param>
/// <param name="Hero">Your hero, any name form, used when the Steam id doesn't match (private match data).</param>
public sealed record ReviewTarget(long MatchId, string? SteamId, string? Hero);

/// <summary>Everything our code read from the match, for the model to turn into a review.</summary>
public sealed record MatchFacts(
    long MatchId,
    string Hero,
    bool Won,
    int DurationSeconds,
    bool Parsed,
    IReadOnlyList<string> Lines);

/// <summary>A finished review, saved to disk so later reviews can point out habits.</summary>
public sealed record MatchReviewRecord
{
    public long MatchId { get; init; }
    public string Hero { get; init; } = "";
    public bool Won { get; init; }
    public DateTimeOffset PlayedAt { get; init; }
    public DateTimeOffset ReviewedAt { get; init; }

    /// <summary>The model's review: one point per line.</summary>
    public string Text { get; init; } = "";

    public string Model { get; init; } = "";

    /// <summary>False when OpenDota hadn't parsed the replay, so the review used basic stats only.</summary>
    public bool Parsed { get; init; }

    /// <summary>The facts the review was written from, kept so it can be checked later.</summary>
    public List<string> Facts { get; init; } = [];
}

/// <summary>Turns an OpenDota match into plain facts about one player: stats, benchmarks, deaths, item timings.</summary>
public sealed class MatchFactsBuilder(DotaDataRepository data)
{
    // A 64-bit Steam id minus this is the 32-bit account id OpenDota uses.
    private const long SteamId64Base = 76561197960265728;

    /// <summary>Items worth a timing in the review: the big ones, not consumables and parts.</summary>
    private const int TimingItemMinCost = 1800;

    /// <returns>Null when the player can't be found in the match.</returns>
    public MatchFacts? Build(OdMatch match, ReviewTarget target)
    {
        var me = FindPlayer(match, target);
        if (me is null) return null;

        var hero = data.GetHero(me.HeroId)?.LocalizedName ?? $"hero {me.HeroId}";
        var won = me.IsRadiant == match.RadiantWin;
        var minutes = Math.Max(1, match.Duration / 60.0);
        var lines = new List<string>
        {
            $"Hero: {hero}. Result: {(won ? "won" : "lost")} after {Clock(match.Duration)}.",
            $"K/D/A: {me.Kills}/{me.Deaths}/{me.Assists}. Last hits {me.LastHits}, denies {me.Denies}. " +
            $"GPM {me.GoldPerMin}, XPM {me.XpPerMin}, level {me.Level}, net worth {me.NetWorth}.",
            $"Hero damage {me.HeroDamage} ({me.HeroDamage / minutes:0} per minute), tower damage {me.TowerDamage}, healing {me.HeroHealing}.",
        };

        if (Lane(me.LaneRole) is { } lane) lines.Add($"Lane: {lane}.");
        if (me.LhT is { Count: > 10 } lh) lines.Add($"Last hits at 10 minutes: {lh[10]}.");
        if (me.LifeStateDead is { } dead) lines.Add($"Time spent dead: {Clock(dead)} ({100.0 * dead / match.Duration:0}% of the game).");

        if (me.KilledBy is { Count: > 0 } killers)
            lines.Add("Killed by: " + string.Join(", ", killers
                .OrderByDescending(k => k.Value)
                .Select(k => $"{data.FindHero(k.Key)?.LocalizedName ?? Pretty(k.Key)} {k.Value}x")) + ".");

        if (me.ObsPlaced is not null || me.SenPlaced is not null)
            lines.Add($"Wards placed: {me.ObsPlaced ?? 0} observer, {me.SenPlaced ?? 0} sentry.");
        if (me.CampsStacked is > 0) lines.Add($"Camps stacked: {me.CampsStacked}.");
        if (me.BuybackCount is > 0) lines.Add($"Buybacks used: {me.BuybackCount}.");

        if (me.PurchaseLog is { Count: > 0 } purchases)
        {
            var timings = purchases
                .Where(p => data.FindItem(p.Key) is { Cost: >= TimingItemMinCost })
                .DistinctBy(p => p.Key)
                .Take(8)
                .Select(p => $"{data.FindItem(p.Key)!.DisplayName} {Clock(p.Time)}")
                .ToList();
            if (timings.Count > 0) lines.Add("Big item timings: " + string.Join(", ", timings) + ".");
        }

        // Percentiles against everyone who played this hero: the fairest "was this good?" measure.
        if (me.Benchmarks is { Count: > 0 } benchmarks)
        {
            var parts = benchmarks
                .Where(b => b.Value.Pct is not null)
                .Select(b => $"{b.Key.Replace('_', ' ')} better than {b.Value.Pct * 100:0}%")
                .ToList();
            if (parts.Count > 0) lines.Add($"Compared with other {hero} players: " + string.Join("; ", parts) + ".");
        }

        // Teammates and enemies, so the model can relate mistakes to the draft.
        lines.Add("My team: " + Names(match.Players.Where(p => p != me && p.IsRadiant == me.IsRadiant)) + ".");
        lines.Add("Enemies: " + Names(match.Players.Where(p => p.IsRadiant != me.IsRadiant)) + ".");

        if (!match.IsParsed)
            lines.Add("The replay is not parsed, so lane, last hits per minute, deaths by hero and item timings are unknown.");

        return new MatchFacts(match.MatchId, hero, won, match.Duration, match.IsParsed, lines);
    }

    private OdMatchPlayer? FindPlayer(OdMatch match, ReviewTarget target)
    {
        if (long.TryParse(target.SteamId, out var steamId))
        {
            var accountId = steamId > SteamId64Base ? steamId - SteamId64Base : steamId;
            if (match.Players.FirstOrDefault(p => p.AccountId == accountId) is { } byAccount) return byAccount;
        }

        // Private match data hides the account id; the hero is unique in a match, so it finds the player too.
        if (string.IsNullOrWhiteSpace(target.Hero)) return null;
        var hero = int.TryParse(target.Hero, out var id) ? data.GetHero(id) : data.FindHero(target.Hero);
        return hero is null ? null : match.Players.FirstOrDefault(p => p.HeroId == hero.Id);
    }

    private string Names(IEnumerable<OdMatchPlayer> players) =>
        string.Join(", ", players.Select(p => data.GetHero(p.HeroId)?.LocalizedName ?? $"hero {p.HeroId}"));

    private static string? Lane(int? role) => role switch
    {
        1 => "safe lane",
        2 => "mid lane",
        3 => "off lane",
        4 => "jungle",
        _ => null,
    };

    private static string Pretty(string npc) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(npc.Replace("npc_dota_hero_", "").Replace("npc_dota_", "").Replace('_', ' '));

    private static string Clock(int seconds) => LiveTipRules.Clock(seconds);
}

/// <summary>Saves reviews as a JSON file (newest first). Thread-safe; register as a singleton.</summary>
public sealed class ReviewStore(string path)
{
    private const int MaxReviews = 100;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Path { get; } = path;

    public static string DefaultPath() =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant", "reviews.json");

    public async Task<List<MatchReviewRecord>> LoadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await ReadAsync(ct); }
        finally { _gate.Release(); }
    }

    /// <summary>Adds or replaces the review of that match.</summary>
    public async Task SaveAsync(MatchReviewRecord review, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = await ReadAsync(ct);
            all.RemoveAll(r => r.MatchId == review.MatchId);
            all.Insert(0, review);
            if (all.Count > MaxReviews) all.RemoveRange(MaxReviews, all.Count - MaxReviews);

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            // Write to a temp file first, so a crash never leaves half a file.
            var temp = Path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(all, Json), ct);
            File.Move(temp, Path, overwrite: true);
        }
        finally { _gate.Release(); }
    }

    private async Task<List<MatchReviewRecord>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(Path)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<MatchReviewRecord>>(await File.ReadAllTextAsync(Path, ct), Json) ?? [];
        }
        catch (JsonException)
        {
            return []; // A damaged file shouldn't stop new reviews.
        }
    }
}
