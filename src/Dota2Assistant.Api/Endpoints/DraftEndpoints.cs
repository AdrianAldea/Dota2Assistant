using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Api.Endpoints;

public static class DraftEndpoints
{
    public static void MapDraftEndpoints(this IEndpointRouteBuilder app)
    {
        // Ranks heroes to pick against the enemy draft. Used by the draft page (/).
        app.MapPost("/draft/suggest", (DraftRequest request, PickSuggester suggester, DotaDataRepository data, FeatureSwitches features) =>
            FeatureEndpoints.Off(features, Feature.Picks)
            ?? (data.IsLoaded
                ? Results.Ok(suggester.Suggest(request))
                : Results.Problem("Hero data is still downloading. Check /data/status.", statusCode: StatusCodes.Status503ServiceUnavailable)));

        // The draft page saves the draft here, so in-game item suggestions know the enemy heroes.
        app.MapGet("/draft/current", (CurrentDraft draft) => draft.State);
        app.MapPut("/draft/current", (DraftState state, CurrentDraft draft) =>
        {
            draft.Set(state);
            return Results.NoContent();
        });

        app.MapGet("/draft/config", (DraftOptions options) => new
        {
            options.ComfortHeroes,
            options.ComfortBonus,
            options.StrengthWeight,
            options.PriorGames,
        });
    }
}
