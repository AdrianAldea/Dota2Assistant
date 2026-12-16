using Dota2Assistant.Api.Detection;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Endpoints;

public static class DetectionEndpoints
{
    public static void MapDetectionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/detect/status", (EnemyDetectionService detection) => detection.Status);

        // The overlay posts the heroes it recognized in Dota's top bar here, every few seconds.
        app.MapPost("/detect/screen", (HeroBarReading reading, ScreenDraft screen, CurrentDraft draft, GameStateStore game,
            DotaDataRepository data, TimeProvider clock, FeatureSwitches features, ILogger<ScreenDraft> log) =>
        {
            if (FeatureEndpoints.Off(features, Feature.ScreenHeroes) is { } off) return off;
            var now = clock.GetUtcNow();
            // Ignore game state left over from before Dota was closed.
            var state = now - game.ReceivedAt < TimeSpan.FromMinutes(1) ? game.Current : null;
            var phase = state?.Map?.GameState;
            // A single portrait is enough during hero selection, so don't trust that layout at any other time.
            if (reading.Layout == BarLayout.Pick && phase is not ("DOTA_GAMERULES_STATE_HERO_SELECTION" or "DOTA_GAMERULES_STATE_STRATEGY_TIME"))
                reading = HeroBarReading.Empty;
            var myHeroId = state?.Hero?.Name is { Length: > 0 } name ? data.FindHero(name)?.Id : null;

            if (screen.Apply(reading, draft.State, RealtimeStats.TeamNumber(state?.Player?.TeamName), myHeroId, now) is { } updated)
            {
                draft.Set(updated);
                log.LogInformation("Recognized enemies on screen: {Enemies}", string.Join(", ", updated.Enemies.Select(e => int.TryParse(e, out var id) ? HeroName(data, id) : e)));
            }
            return Results.Ok(new { phase });
        });

        app.MapGet("/detect/screen", (ScreenDraft screen, DotaDataRepository data) => new
        {
            lastReadingAt = screen.LastReadingAt,
            left = screen.LastReading.Left.Select(id => HeroName(data, id)),
            right = screen.LastReading.Right.Select(id => HeroName(data, id)),
            mySide = screen.LastReading.MySide,
            layout = screen.LastReading.Layout,
        });

        // What the overlay should look for in the bottom HUD: the enemies' ability icons (to know which enemy is selected)
        // and the item icons. Empty while no match is running, so the overlay doesn't search the screen for nothing.
        app.MapGet("/detect/items/targets", async (CurrentDraft draft, GameStateStore game, DotaDataRepository data,
            HeroAbilities abilities, TimeProvider clock, FeatureSwitches features, CancellationToken ct) =>
        {
            var state = clock.GetUtcNow() - game.ReceivedAt < TimeSpan.FromMinutes(1) ? game.Current : null;
            // Turned off = nothing to look for, so the overlay stops reading the screen.
            var inGame = features.IsOn(Feature.ScreenItems)
                         && state?.Map?.GameState is "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS" or "DOTA_GAMERULES_STATE_PRE_GAME";
            if (!inGame || !data.IsLoaded)
                return Results.Ok(new { inGame = false, enemies = Array.Empty<object>(), items = Array.Empty<string>() });

            var enemies = new List<object>();
            foreach (var hero in draft.State.Enemies.Select(e => data.Resolve(e)).OfType<Hero>())
                enemies.Add(new { hero.Id, hero.Name, Abilities = await abilities.ForAsync(hero.Name, ct) });

            // Items that cost something: recipes and free items look alike or don't matter for counters.
            var items = data.Data.Items.Where(i => i.Cost > 0 && !i.Key.StartsWith("recipe_", StringComparison.Ordinal)).Select(i => i.Key);
            return Results.Ok(new { inGame = true, enemies, items });
        });

        // The overlay posts the selected enemy and the items it saw. New items are logged with the game clock.
        app.MapPost("/detect/items", (EnemyItemReading reading, EnemyItemLog log, CurrentDraft draft, GameStateStore game,
            DotaDataRepository data, FeatureSwitches features, ILogger<EnemyItemLog> logger) =>
        {
            if (FeatureEndpoints.Off(features, Feature.ScreenItems) is { } off) return off;
            var state = game.Current;
            // Only enemies from the draft: the overlay only searches for their abilities, this guards against a stray reading.
            var enemyIds = draft.State.Enemies.Select(e => data.Resolve(e)).OfType<Hero>().Select(h => h.Id);
            if (!enemyIds.Contains(reading.HeroId) || state?.Map is null)
                return Results.BadRequest(new { message = "Not an enemy hero of this match." });

            var known = reading with { Items = [.. reading.Items.Where(k => data.FindItem(k) is not null)] };
            var added = log.Record(state.Map.Matchid, known, state.Map.ClockTime ?? 0);
            if (added.Count > 0)
                logger.LogInformation("Seen on {Hero}: {Items}", HeroName(data, reading.HeroId),
                    string.Join(", ", added.Select(a => data.FindItem(a.ItemKey)?.DisplayName ?? a.ItemKey)));
            return Results.Ok(new { added = added.Count });
        });

        // Enemy items seen this match, for the pages and for testing.
        app.MapGet("/detect/items", (EnemyItemLog log, DotaDataRepository data) => log.All.Select(s => new
        {
            Hero = HeroName(data, s.HeroId),
            Item = data.FindItem(s.ItemKey)?.DisplayName ?? s.ItemKey,
            s.ItemKey,
            FirstSeen = Core.Coach.LiveTipRules.Clock(s.FirstSeenClock),
        }));
    }

    static string HeroName(DotaDataRepository data, int id) => data.GetHero(id)?.LocalizedName ?? $"#{id}";
}