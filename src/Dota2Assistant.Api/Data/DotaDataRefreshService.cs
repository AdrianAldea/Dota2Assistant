using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Api.Data;

/// <summary>
/// On startup loads the cached data (instant), then downloads fresh data from OpenDota
/// whenever the cache is older than OpenDota:RefreshAfter. Checks once an hour.
/// </summary>
public sealed class DotaDataRefreshService(
    DotaDataCache cache,
    DotaDataRepository repository,
    DotaDataUpdater updater,
    OpenDotaOptions options,
    TimeProvider clock,
    ILogger<DotaDataRefreshService> log) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await LoadCacheAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = CheckInterval;
            var age = clock.GetUtcNow() - repository.Data.FetchedAt;

            var full = !repository.IsLoaded || age > options.RefreshAfter || repository.Data.Version < DotaData.CurrentVersion;
            // A cache from before abilities were added: fetch just those, the rest is still fresh.
            var abilitiesOnly = !full && repository.Data.HeroAbilities.Count == 0;
            if (full || abilitiesOnly)
            {
                try
                {
                    if (full) await updater.UpdateAsync(stoppingToken);
                    else await updater.UpdateAbilitiesAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    log.LogError("Updating Dota data from OpenDota failed: {Error}. Retrying in {Minutes} minutes.",
                        ex.Message, RetryAfterFailure.TotalMinutes);
                    wait = RetryAfterFailure;
                }
            }

            await Task.Delay(wait, clock, stoppingToken);
        }
    }

    private async Task LoadCacheAsync(CancellationToken ct)
    {
        try
        {
            var data = await cache.LoadAsync(ct);
            if (data is null)
            {
                log.LogInformation("No cached Dota data yet at {Path}. First download starts now and takes a few minutes.", cache.Path);
                return;
            }

            repository.Replace(data);
            log.LogInformation("Loaded cached Dota data from {FetchedAt:u}: {Heroes} heroes, {Items} items",
                data.FetchedAt, data.Heroes.Count, data.Items.Count);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Could not read the cache at {Path}: {Error}. Downloading fresh data.", cache.Path, ex.Message);
        }
    }
}
