using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;

namespace Dota2Assistant.Api.Endpoints;

public static class DraftEndpoints
{
    public static void MapDraftEndpoints(this IEndpointRouteBuilder app)
    {
        // Ranks heroes to pick against the enemy draft. Used by the draft page (/).
        app.MapPost("/draft/suggest", (DraftRequest request, PickSuggester suggester, DotaDataRepository data) =>
            data.IsLoaded
                ? Results.Ok(suggester.Suggest(request))
                : Results.Problem("Hero data is still downloading. Check /data/status.", statusCode: StatusCodes.Status503ServiceUnavailable));

        app.MapGet("/draft/config", (DraftOptions options) => new
        {
            options.ComfortHeroes,
            options.ComfortBonus,
            options.StrengthWeight,
            options.PriorGames,
        });
    }
}
