using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Api.Detection;

/// <summary>
/// Which abilities each hero has, from OpenDota, so the overlay knows which ability icons belong to which enemy.
/// Taken from the daily hero data when it has them; otherwise downloaded once per run when the overlay first asks,
/// and again after a failure (at most every 10 minutes).
/// </summary>
public sealed class HeroAbilities(OpenDotaClient openDota, DotaDataRepository data, TimeProvider clock, ILogger<HeroAbilities> log)
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, List<string>>? _byHero;
    private DateTimeOffset _nextTry;

    /// <summary>Ability names of a hero (npc_dota_hero_x), without hidden placeholders. Empty when not loaded yet.</summary>
    public async Task<IReadOnlyList<string>> ForAsync(string heroName, CancellationToken ct)
    {
        if (data.FindHero(heroName) is { } hero && data.GetAbilities(hero) is { Count: > 0 } known)
            return [.. known.Select(a => a.Key)];

        if (_byHero is null && clock.GetUtcNow() >= _nextTry)
        {
            await _gate.WaitAsync(ct);
            try
            {
                if (_byHero is null && clock.GetUtcNow() >= _nextTry)
                {
                    try
                    {
                        var all = await openDota.GetHeroAbilitiesAsync(ct);
                        // "generic_hidden" fills empty slots; it isn't a real ability and has no icon.
                        _byHero = all.ToDictionary(kv => kv.Key,
                            kv => kv.Value.Abilities.Where(a => !a.Contains("hidden", StringComparison.Ordinal) && !a.Contains("empty", StringComparison.Ordinal)).ToList());
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { InnerException: TimeoutException } or System.Text.Json.JsonException)
                    {
                        _nextTry = clock.GetUtcNow() + RetryAfter;
                        log.LogWarning("Couldn't get hero abilities from OpenDota: {Error}", ex.Message);
                    }
                }
            }
            finally { _gate.Release(); }
        }
        return _byHero?.GetValueOrDefault(heroName) ?? [];
    }
}
