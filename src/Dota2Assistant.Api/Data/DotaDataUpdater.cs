using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Api.Data;

/// <summary>Downloads a fresh <see cref="DotaData"/> from OpenDota, then saves and publishes it.</summary>
public sealed class DotaDataUpdater(
    OpenDotaClient openDota,
    DotaDataRepository repository,
    DotaDataCache cache,
    TimeProvider clock,
    ILogger<DotaDataUpdater> log)
{
    private readonly SemaphoreSlim _running = new(1, 1);

    public bool IsRunning => _running.CurrentCount == 0;
    public string? Progress { get; private set; }

    /// <summary>Returns false if an update is already running.</summary>
    public async Task<bool> UpdateAsync(CancellationToken ct)
    {
        if (!await _running.WaitAsync(0, ct))
            return false;

        try
        {
            var data = await DownloadAsync(ct);
            await cache.SaveAsync(data, ct);
            repository.Replace(data);
            log.LogInformation("Dota data updated: {Heroes} heroes, {Items} items, saved to {Path}",
                data.Heroes.Count, data.Items.Count, cache.Path);
            return true;
        }
        finally
        {
            Progress = null;
            _running.Release();
        }
    }

    /// <summary>
    /// Downloads only the hero abilities and adds them to the current data (two requests). Used when the cache
    /// is from before abilities were added, so the coach gets them without downloading everything again.
    /// Returns false if an update is already running.
    /// </summary>
    public async Task<bool> UpdateAbilitiesAsync(CancellationToken ct)
    {
        if (!await _running.WaitAsync(0, ct))
            return false;

        try
        {
            var data = repository.Data with { HeroAbilities = await DownloadAbilitiesAsync(ct) };
            await cache.SaveAsync(data, ct);
            repository.Replace(data);
            log.LogInformation("Hero abilities downloaded for {Heroes} heroes", data.HeroAbilities.Count);
            return true;
        }
        finally
        {
            _running.Release();
        }
    }

    private async Task<Dictionary<string, List<AbilityInfo>>> DownloadAbilitiesAsync(CancellationToken ct) =>
        DotaDataMapper.ToHeroAbilities(await openDota.GetHeroAbilitiesAsync(ct), await openDota.GetAbilitiesAsync(ct));

    private async Task<DotaData> DownloadAsync(CancellationToken ct)
    {
        log.LogInformation("Downloading hero and item data from OpenDota...");
        var heroes = (await openDota.GetHeroStatsAsync(ct)).Select(DotaDataMapper.ToHero).OrderBy(h => h.Id).ToList();
        var items = DotaDataMapper.ToItems(await openDota.GetItemsAsync(ct));
        // Abilities are a nice extra: a failure here keeps the previous ones rather than failing the whole update.
        var previousAbilities = repository.Data.HeroAbilities;
        Dictionary<string, List<AbilityInfo>> abilities;
        try
        {
            abilities = await DownloadAbilitiesAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            log.LogWarning("Could not download hero abilities: {Error}. Keeping the previous ones.", ex.Message);
            abilities = previousAbilities;
        }

        // Per-hero data: two calls per hero, rate limited, so this takes a few minutes.
        // If one hero fails we keep its previous data instead of failing the whole update.
        var previous = repository.Data;
        var matchups = new Dictionary<int, List<Matchup>>();
        var builds = new Dictionary<int, ItemBuild>();
        var failed = 0;

        for (var i = 0; i < heroes.Count; i++)
        {
            var hero = heroes[i];
            Progress = $"{i + 1}/{heroes.Count} {hero.LocalizedName}";
            try
            {
                matchups[hero.Id] = DotaDataMapper.ToMatchups(await openDota.GetMatchupsAsync(hero.Id, ct));
                builds[hero.Id] = DotaDataMapper.ToItemBuild(await openDota.GetItemPopularityAsync(hero.Id, ct));
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
            {
                failed++;
                log.LogWarning("Could not download data for {Hero}: {Error}. Keeping the previous data.", hero.LocalizedName, ex.Message.TrimEnd('.'));
                if (previous.Matchups.TryGetValue(hero.Id, out var oldMatchups)) matchups[hero.Id] = oldMatchups;
                if (previous.ItemBuilds.TryGetValue(hero.Id, out var oldBuild)) builds[hero.Id] = oldBuild;

                // Usually OpenDota's rate limit. Saving now would leave many heroes without matchups until tomorrow's
                // refresh, and going on would only use up more of the daily limit. Keep the previous data and try later.
                if (failed > heroes.Count / 5)
                    throw new HttpRequestException($"OpenDota failed for {failed} heroes (often its rate limit). The previous data is kept.");
            }

            if ((i + 1) % 20 == 0)
                log.LogInformation("Downloaded data for {Done}/{Total} heroes", i + 1, heroes.Count);
        }

        return new DotaData
        {
            Version = DotaData.CurrentVersion,
            FetchedAt = clock.GetUtcNow(),
            Heroes = heroes,
            Items = items,
            Matchups = matchups,
            ItemBuilds = builds,
            HeroAbilities = abilities,
        };
    }
}
