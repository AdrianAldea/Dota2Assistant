using System.Net.Http.Json;
using System.Text.Json;

namespace Dota2Assistant.Core.OpenDota;

public sealed class OpenDotaOptions
{
    public const string Section = "OpenDota";

    public string BaseUrl { get; set; } = "https://api.opendota.com/api/";

    /// <summary>Optional. Without a key OpenDota allows about 60 requests per minute.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Minimum time between requests, to stay under the rate limit.</summary>
    public TimeSpan MinRequestInterval { get; set; } = TimeSpan.FromSeconds(1.1);

    /// <summary>Where the downloaded data is cached. Empty = %LOCALAPPDATA%/Dota2Assistant/dota-data.json.</summary>
    public string? CachePath { get; set; }

    /// <summary>How old the cache may get before it is downloaded again.</summary>
    public TimeSpan RefreshAfter { get; set; } = TimeSpan.FromHours(24);
}

/// <summary>Thin client for the OpenDota API. Calls are serialized and spaced out by MinRequestInterval.</summary>
public sealed class OpenDotaClient(HttpClient http, OpenDotaOptions options, TimeProvider clock)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        // Some endpoints send ids as strings ("hero_id": "2").
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;

    public Task<List<OdHeroStats>> GetHeroStatsAsync(CancellationToken ct) =>
        GetAsync<List<OdHeroStats>>("heroStats", ct);

    public Task<Dictionary<string, OdItem>> GetItemsAsync(CancellationToken ct) =>
        GetAsync<Dictionary<string, OdItem>>("constants/items", ct);

    public Task<List<OdMatchup>> GetMatchupsAsync(int heroId, CancellationToken ct) =>
        GetAsync<List<OdMatchup>>($"heroes/{heroId}/matchups", ct);

    public Task<OdItemPopularity> GetItemPopularityAsync(int heroId, CancellationToken ct) =>
        GetAsync<OdItemPopularity>($"heroes/{heroId}/itemPopularity", ct);

    /// <summary>Every hero's abilities, keyed by hero name (npc_dota_hero_antimage). Used to recognize a selected enemy on screen.</summary>
    public Task<Dictionary<string, OdHeroAbilities>> GetHeroAbilitiesAsync(CancellationToken ct) =>
        GetAsync<Dictionary<string, OdHeroAbilities>>("constants/hero_abilities", ct);

    /// <summary>Every ability's display name and tooltip, keyed by ability name (legion_commander_duel). About 2 MB.</summary>
    public Task<Dictionary<string, OdAbility>> GetAbilitiesAsync(CancellationToken ct) =>
        GetAsync<Dictionary<string, OdAbility>>("constants/abilities", ct);

    /// <summary>Your games per hero over the last <paramref name="days"/> days. Empty when the profile is private.</summary>
    public Task<List<OdPlayerHero>> GetPlayerHeroesAsync(long accountId, int days, CancellationToken ct) =>
        GetAsync<List<OdPlayerHero>>($"players/{accountId}/heroes?date={days}", ct);

    /// <summary>One match, or null when OpenDota doesn't have it yet (it usually appears a few minutes after the game).</summary>
    public async Task<OdMatch?> GetMatchAsync(long matchId, CancellationToken ct)
    {
        try
        {
            return await GetAsync<OdMatch>($"matches/{matchId}", ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>Asks OpenDota to download and parse the replay, which adds detailed stats after a few minutes.</summary>
    public Task RequestParseAsync(long matchId, CancellationToken ct) =>
        SendAsync(async url =>
        {
            using var response = await http.PostAsync(url, content: null, ct);
            response.EnsureSuccessStatusCode();
            return true;
        }, $"request/{matchId}", ct);

    private Task<T> GetAsync<T>(string path, CancellationToken ct) =>
        SendAsync(async url => await http.GetFromJsonAsync<T>(url, Json, ct)
                               ?? throw new InvalidOperationException($"OpenDota returned an empty response for {path}"), path, ct);

    // All requests go through here: one at a time, spaced out by MinRequestInterval, with the API key added.
    private async Task<T> SendAsync<T>(Func<string, Task<T>> send, string path, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var wait = _lastRequest + options.MinRequestInterval - clock.GetUtcNow();
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, clock, ct);

            var url = string.IsNullOrWhiteSpace(options.ApiKey)
                ? path
                : $"{path}{(path.Contains('?') ? '&' : '?')}api_key={Uri.EscapeDataString(options.ApiKey)}";

            try
            {
                return await send(url);
            }
            finally
            {
                _lastRequest = clock.GetUtcNow();
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
