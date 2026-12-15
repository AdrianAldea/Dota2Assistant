using Dota2Assistant.Api.Detection;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Endpoints;

public static class DetectionEndpoints
{
    public static void MapDetectionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/detect/status", (EnemyDetectionService detection) => detection.Status);

        // The overlay posts the heroes it recognized in Dota's top bar here, every few seconds.
        app.MapPost("/detect/screen", (HeroBarReading reading, ScreenDraft screen, CurrentDraft draft, GameStateStore game,
            DotaDataRepository data, TimeProvider clock, ILogger<ScreenDraft> log) =>
        {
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
            return new { phase };
        });

        app.MapGet("/detect/screen", (ScreenDraft screen, DotaDataRepository data) => new
        {
            lastReadingAt = screen.LastReadingAt,
            left = screen.LastReading.Left.Select(id => HeroName(data, id)),
            right = screen.LastReading.Right.Select(id => HeroName(data, id)),
            mySide = screen.LastReading.MySide,
            layout = screen.LastReading.Layout,
        });
    }

    static string HeroName(DotaDataRepository data, int id) => data.GetHero(id)?.LocalizedName ?? $"#{id}";
}