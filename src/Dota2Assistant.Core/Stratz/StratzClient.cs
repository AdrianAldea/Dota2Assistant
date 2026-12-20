using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Dota2Assistant.Core.Stratz;

public sealed class StratzOptions
{
    public const string Section = "Stratz";

    public string BaseUrl { get; set; } = "https://api.stratz.com/";

    /// <summary>
    /// Your free STRATZ API token: sign in at https://stratz.com with Steam, then open https://stratz.com/api.
    /// Keep it out of the repo: dotnet user-secrets set "Stratz:Token" "..." (or the STRATZ_API_TOKEN environment variable).
    /// </summary>
    public string? Token { get; set; }

    /// <summary>
    /// Your rank bracket, so the numbers come from games like yours: HERALD_GUARDIAN, CRUSADER_ARCHON, LEGEND_ANCIENT
    /// or DIVINE_IMMORTAL. Empty = all public games.
    /// </summary>
    public string Bracket { get; set; } = "";

    /// <summary>Heroes per request. Each hero adds two fields to one GraphQL query, and one request counts once against the daily limit.</summary>
    public int HeroesPerRequest { get; set; } = 8;

    /// <summary>Pause between two requests, to stay well under STRATZ's rate limit.</summary>
    public TimeSpan RequestInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    public bool HasToken => !string.IsNullOrWhiteSpace(Token);

    /// <summary>The bracket as STRATZ spells it, or null for all games.</summary>
    public string? BracketOrNull => Brackets.Contains(Bracket?.Trim().ToUpperInvariant()) ? Bracket!.Trim().ToUpperInvariant() : null;

    public static readonly IReadOnlySet<string?> Brackets = new HashSet<string?>
    {
        "HERALD_GUARDIAN", "CRUSADER_ARCHON", "LEGEND_ANCIENT", "DIVINE_IMMORTAL",
    };

    /// <summary>"Legend–Ancient" for the prompts, or "all brackets".</summary>
    public static string Describe(string? bracket) => bracket switch
    {
        "HERALD_GUARDIAN" => "Herald–Guardian",
        "CRUSADER_ARCHON" => "Crusader–Archon",
        "LEGEND_ANCIENT" => "Legend–Ancient",
        "DIVINE_IMMORTAL" => "Divine–Immortal",
        _ => "all brackets",
    };
}

/// <summary>How one hero did against one enemy hero (on the other team) in public games.</summary>
public sealed record StratzVs(int EnemyHeroId, int Games, int Wins)
{
    public double WinRate => Games == 0 ? 0 : (double)Wins / Games;
}

/// <summary>How one hero's lane went against one enemy hero that laned against it: won, even (draw) or lost.</summary>
public sealed record StratzLane(int EnemyHeroId, int Games, int Wins, int Draws, int Losses)
{
    public double WinRate => Games == 0 ? 0 : (double)Wins / Games;
    public double LossRate => Games == 0 ? 0 : (double)Losses / Games;
}

/// <summary>Everything STRATZ told us about one hero.</summary>
public sealed record StratzHeroStats(int HeroId, IReadOnlyList<StratzVs> Vs, IReadOnlyList<StratzLane> Lanes);

/// <summary>The STRATZ data the knowledge index is built from. An interface so tests can use a fake.</summary>
public interface IStratzSource
{
    /// <param name="progress">Called after each request with (heroes done, heroes in total).</param>
    Task<IReadOnlyList<StratzHeroStats>> GetHeroStatsAsync(IReadOnlyList<int> heroIds, string? bracket,
        CancellationToken ct, IProgress<(int Done, int Total)>? progress = null);
}

/// <summary>
/// A small client for the STRATZ GraphQL API (https://api.stratz.com/graphql): public-game matchups and lane
/// results per rank bracket. Unlike OpenDota's matchup data (pro games), these come from pubs like yours.
///
/// How GraphQL works here: there is one URL, and the query text says which fields we want. We ask for several heroes
/// in one request by giving each field an alias ("m1", "l1", ...), because STRATZ counts requests, not fields.
/// </summary>
public sealed class StratzClient(HttpClient http, StratzOptions options) : IStratzSource
{
    public async Task<IReadOnlyList<StratzHeroStats>> GetHeroStatsAsync(IReadOnlyList<int> heroIds, string? bracket,
        CancellationToken ct, IProgress<(int Done, int Total)>? progress = null)
    {
        if (!options.HasToken)
            throw new InvalidOperationException("No STRATZ token. Get one at https://stratz.com/api and set Stratz:Token.");

        var result = new List<StratzHeroStats>();
        var batchSize = Math.Max(1, options.HeroesPerRequest);
        for (var i = 0; i < heroIds.Count; i += batchSize)
        {
            if (i > 0 && options.RequestInterval > TimeSpan.Zero) await Task.Delay(options.RequestInterval, ct);
            var batch = heroIds.Skip(i).Take(batchSize).ToList();
            using var data = await QueryAsync(BuildQuery(batch, bracket), ct);
            result.AddRange(batch.Select(h => Parse(h, data.RootElement)));
            progress?.Report((Math.Min(i + batchSize, heroIds.Count), heroIds.Count));
        }
        return result;
    }

    /// <summary>
    /// One GraphQL query for several heroes. For hero 2 it asks for:
    ///   m2: matchUp(heroId: 2, ...)      win/loss against every enemy hero
    ///   l2: laneOutcome(heroId: 2, ...)  how the lane went against every enemy laner
    /// </summary>
    public static string BuildQuery(IEnumerable<int> heroIds, string? bracket)
    {
        // The bracket is checked against a fixed list before it gets here, so it can't inject anything into the query.
        var bracketArg = StratzOptions.Brackets.Contains(bracket) ? $", bracketBasicIds: [{bracket}]" : "";
        var sb = new StringBuilder("{ heroStats {");
        foreach (var h in heroIds)
        {
            sb.Append($" m{h}: matchUp(heroId: {h}, take: 200{bracketArg}) {{ heroId vs {{ heroId2 matchCount winCount }} }}");
            sb.Append($" l{h}: laneOutcome(heroId: {h}, isWith: false{bracketArg}) {{ heroId2 matchCount winCount drawCount lossCount }}");
        }
        return sb.Append(" } }").ToString();
    }

    /// <summary>Reads one hero's two aliased fields out of the answer. Missing fields just mean no data.</summary>
    public static StratzHeroStats Parse(int heroId, JsonElement data)
    {
        var vs = new List<StratzVs>();
        var lanes = new List<StratzLane>();
        if (data.TryGetProperty("heroStats", out var stats) && stats.ValueKind == JsonValueKind.Object)
        {
            // matchUp is a list with one entry per hero asked for (we ask for one).
            if (stats.TryGetProperty($"m{heroId}", out var matchUps) && matchUps.ValueKind == JsonValueKind.Array)
                foreach (var entry in matchUps.EnumerateArray())
                    if (entry.TryGetProperty("vs", out var rows) && rows.ValueKind == JsonValueKind.Array)
                        foreach (var r in rows.EnumerateArray())
                            vs.Add(new StratzVs(Int(r, "heroId2"), Int(r, "matchCount"), Int(r, "winCount")));

            if (stats.TryGetProperty($"l{heroId}", out var laneRows) && laneRows.ValueKind == JsonValueKind.Array)
                foreach (var r in laneRows.EnumerateArray())
                    lanes.Add(new StratzLane(Int(r, "heroId2"), Int(r, "matchCount"), Int(r, "winCount"), Int(r, "drawCount"), Int(r, "lossCount")));
        }
        return new StratzHeroStats(heroId, vs.Where(v => v.EnemyHeroId > 0).ToList(), lanes.Where(l => l.EnemyHeroId > 0).ToList());
    }

    /// <summary>Sends one query and returns its "data" part. Waits and retries when STRATZ says we are too fast (429).</summary>
    private async Task<JsonDocument> QueryAsync(string query, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "graphql")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { query }), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token!.Trim());
            // STRATZ refuses requests without this exact User-Agent.
            request.Headers.UserAgent.ParseAdd("STRATZ_API");

            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(30 * attempt), ct);
                continue;
            }
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new HttpRequestException($"STRATZ refused the token ({(int)response.StatusCode}). Check Stratz:Token, or get a new one at https://stratz.com/api.");

            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"STRATZ returned {(int)response.StatusCode}: {Short(body)}");

            var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            // GraphQL reports problems inside a 200 answer, in "errors".
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                var messages = string.Join(" | ", errors.EnumerateArray()
                    .Select(e => e.TryGetProperty("message", out var m) ? m.GetString() : null).OfType<string>());
                doc.Dispose();
                throw new HttpRequestException($"STRATZ could not answer the query: {Short(messages)}");
            }
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw new HttpRequestException("STRATZ answered without data.");
            }
            var result = JsonDocument.Parse(data.GetRawText());
            doc.Dispose();
            return result;
        }
    }

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static string Short(string text) => text.Length <= 300 ? text : text[..300] + "…";
}
