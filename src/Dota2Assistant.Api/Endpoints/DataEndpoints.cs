using Dota2Assistant.Api.Data;
using Dota2Assistant.Core.Data;

namespace Dota2Assistant.Api.Endpoints;

public static class DataEndpoints
{
    public static void MapDataEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/data/status", (DotaDataRepository repo, DotaDataUpdater updater, DotaDataCache cache) => new
        {
            loaded = repo.IsLoaded,
            fetchedAt = repo.IsLoaded ? repo.Data.FetchedAt : (DateTimeOffset?)null,
            heroes = repo.Data.Heroes.Count,
            items = repo.Data.Items.Count,
            heroesWithMatchups = repo.Data.Matchups.Count,
            updating = updater.IsRunning,
            progress = updater.Progress,
            cachePath = cache.Path,
        });

        // Starts a download in the background; poll /data/status for progress.
        app.MapPost("/data/refresh", (DotaDataUpdater updater, IHostApplicationLifetime lifetime, ILogger<DotaDataUpdater> log) =>
        {
            if (updater.IsRunning)
                return Results.Conflict(new { message = "An update is already running", progress = updater.Progress });

            _ = Task.Run(async () =>
            {
                try { await updater.UpdateAsync(lifetime.ApplicationStopping); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError("Manual data refresh failed: {Error}", ex.Message);
                }
            });
            return Results.Accepted("/data/status");
        });

        app.MapGet("/heroes", (DotaDataRepository repo) =>
            repo.Heroes.Select(h => new { h.Id, h.Name, h.LocalizedName, h.PrimaryAttr, h.Roles, pubWinRate = Math.Round(h.PubWinRate, 4) }));

        // {hero} can be an id (2), a GSI name (npc_dota_hero_axe), a short name (axe) or the display name (Axe).
        app.MapGet("/heroes/{hero}", (string hero, DotaDataRepository repo) =>
            Resolve(hero, repo) is { } h ? Results.Ok(h) : HeroNotFound(hero));

        // Who this hero does best and worst against. Only enemies with at least minGames are counted.
        app.MapGet("/heroes/{hero}/matchups", (string hero, DotaDataRepository repo, int top = 10, int minGames = 30) =>
        {
            if (Resolve(hero, repo) is not { } h)
                return HeroNotFound(hero);

            var rows = repo.GetMatchups(h.Id)
                .Where(m => m.Games >= minGames)
                .Select(m => new
                {
                    enemy = repo.GetHero(m.EnemyHeroId)?.LocalizedName ?? $"#{m.EnemyHeroId}",
                    enemyId = m.EnemyHeroId,
                    games = m.Games,
                    winRate = Math.Round(m.WinRate, 4),
                })
                .OrderByDescending(m => m.winRate)
                .ToList();

            return Results.Ok(new
            {
                hero = h.LocalizedName,
                bestAgainst = rows.Take(top),
                // Skip the ones already listed as best, so short lists don't repeat heroes.
                worstAgainst = rows.Skip(Math.Max(top, rows.Count - top)).Reverse(),
            });
        });

        // Most bought items per game stage.
        app.MapGet("/heroes/{hero}/items", (string hero, DotaDataRepository repo, int top = 8) =>
        {
            if (Resolve(hero, repo) is not { } h)
                return HeroNotFound(hero);

            if (repo.GetItemBuild(h.Id) is not { } build)
                return Results.NotFound(new { message = $"No item data for {h.LocalizedName} yet" });

            object Stage(List<ItemCount> items) => items.Take(top).Select(i => new
            {
                item = repo.GetItem(i.ItemId)?.DisplayName ?? $"#{i.ItemId}",
                cost = repo.GetItem(i.ItemId)?.Cost,
                count = i.Count,
            });

            return Results.Ok(new
            {
                hero = h.LocalizedName,
                start = Stage(build.Start),
                early = Stage(build.Early),
                mid = Stage(build.Mid),
                late = Stage(build.Late),
            });
        });
    }

    private static Hero? Resolve(string hero, DotaDataRepository repo) =>
        int.TryParse(hero, out var id) ? repo.GetHero(id) : repo.FindHero(hero);

    private static IResult HeroNotFound(string hero) =>
        Results.NotFound(new { message = $"Unknown hero '{hero}'. Check /data/status: the data may still be downloading." });
}
