using Dota2Assistant.Api.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Endpoints;

public static class ItemEndpoints
{
    public static void MapItemEndpoints(this IEndpointRouteBuilder app)
    {
        // What to buy next. Everything defaults to the live game (GSI) and the draft entered on the draft page;
        // query parameters override, which is handy for testing without the game:
        //   /items/suggest?hero=axe&gold=2500&time=900&owned=item_blink,item_phase_boots&enemies=Riki,Lion
        app.MapGet("/items/suggest", (
            ItemSuggester suggester, DotaDataRepository data, GameStateStore game, CurrentDraft draft, EnemyItemLog enemyItems,
            FeatureSwitches features, string? hero, int? gold, int? time, string? owned, string? enemies, int top = 6) =>
        {
            if (FeatureEndpoints.Off(features, Feature.Items) is { } off) return off;
            if (!data.IsLoaded)
                return Results.Problem("Hero data is still downloading. Check /data/status.", statusCode: StatusCodes.Status503ServiceUnavailable);

            var state = game.Current;
            var heroName = hero ?? state?.Hero?.Name;
            if (string.IsNullOrEmpty(heroName))
                return Results.NotFound(new { message = "No hero yet. Pick a hero in Dota 2, or pass ?hero=axe." });

            var ownedItems = owned is not null
                ? Split(owned)
                : LiveGame.OwnedItems(state);

            var result = suggester.Suggest(new ItemRequest
            {
                Hero = heroName,
                Gold = gold ?? state?.Player?.Gold ?? 0,
                GameTime = time ?? state?.Map?.ClockTime ?? 0,
                OwnedItems = ownedItems,
                Enemies = enemies is not null ? Split(enemies) : draft.State.Enemies,
                // Items seen on enemies only count for the live draft, not for enemies given in the URL.
                EnemyItems = enemies is null ? enemyItems.ForSuggester() : [],
                Top = top,
            });

            return result is null
                ? Results.NotFound(new { message = $"Unknown hero '{heroName}'" })
                : Results.Ok(result);
        });
    }

    private static List<string> Split(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
