using Dota2Assistant.Core.Items;
using Dota2Assistant.Api.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Endpoints;

public static class GsiEndpoints
{
    public static void MapGsiEndpoints(this IEndpointRouteBuilder app, string expectedToken)
    {
        // Dota 2 posts the game state here (see gsi/gamestate_integration_dota2assistant.cfg).
        app.MapPost("/gsi", async (HttpRequest request, GameStateStore store, GameEventFormatter formatter,
            CurrentDraft draft, ScreenDraft screen, EnemyItemLog enemyItems, TimeProvider clock, ILogger<GameStateStore> log) =>
        {
            using var reader = new StreamReader(request.Body);
            var json = await reader.ReadToEndAsync();

            GameState? state;
            try
            {
                state = GsiJson.Parse(json);
            }
            catch (System.Text.Json.JsonException ex)
            {
                log.LogWarning("Received GSI payload that is not valid JSON: {Error}", ex.Message);
                return Results.BadRequest();
            }

            if (state is null)
                return Results.BadRequest();

            if (state.Auth?.Token != expectedToken)
            {
                log.LogWarning("Rejected GSI payload with a wrong or missing auth token");
                return Results.Unauthorized();
            }

            foreach (var e in store.Update(state, json, clock.GetUtcNow()))
            {
                log.LogInformation("{Event}", formatter.Describe(e));
                // The heroes of the last match would otherwise drive the pick suggestions of this one.
                if (e is NewMatchStarted)
                {
                    draft.Set(new DraftState { Source = "new-match" });
                    screen.Reset();
                    enemyItems.Clear();
                }
            }

            return Results.Ok();
        });

        // Latest parsed state, for debugging and for the future overlay/UI.
        app.MapGet("/state", (GameStateStore store, TimeProvider clock) =>
            store.Current is null
                ? Results.NotFound(new { message = "No game state received yet. Is Dota 2 running with the cfg file installed?" })
                : Results.Ok(new
                {
                    receivedAt = store.ReceivedAt,
                    // Dota sends at least every 30 seconds while it runs, so an old state means Dota was closed.
                    ageSeconds = (int)(clock.GetUtcNow() - store.ReceivedAt!.Value).TotalSeconds,
                    state = store.Current with { Auth = null },
                }));

        // Exactly what Dota 2 sent last, useful to discover fields we don't model yet.
        // Local debugging only: it includes the auth token.
        app.MapGet("/state/raw", (GameStateStore store) =>
            store.RawJson is null ? Results.NotFound() : Results.Text(store.RawJson, "application/json"));
    }
}
