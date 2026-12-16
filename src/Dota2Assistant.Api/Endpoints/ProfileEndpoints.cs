using Dota2Assistant.Api.Data;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Api.Endpoints;

/// <summary>Your hero pool, shown on the Profile tab and used as automatic comfort heroes in pick suggestions.</summary>
public static class ProfileEndpoints
{
    /// <summary>steam_id: Steam id 64 or account id. Empty = the one from settings or from Dota 2.</summary>
    public sealed record ProfileRefreshRequest(string? SteamId);

    public static void MapProfileEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/profile", (HeroPool pool, HeroPoolService service, DraftOptions options, FeatureSwitches features) => new
        {
            enabled = features.IsOn(Feature.HeroPool),
            accountId = service.AccountId,
            problem = service.Problem,
            comfortBonus = options.ComfortBonus,
            profile = pool.Current,
        });

        // Fetches the pool now, for another account if steam_id is given.
        app.MapPost("/profile/refresh", async (ProfileRefreshRequest? request, HeroPoolService service, HeroPool pool,
            DotaDataRepository data, FeatureSwitches features, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.HeroPool) is { } off) return off;
            if (!data.IsLoaded)
                return Results.Problem("Hero data is still downloading. Check /data/status.", statusCode: StatusCodes.Status503ServiceUnavailable);

            var account = HeroPool.ToAccountId(request?.SteamId) ?? service.AccountId;
            if (account is null)
                return Results.BadRequest(new { message = "No Steam id yet. Enter it, or start Dota 2 so it can be read from the game." });

            return await service.RefreshAsync(account.Value, ct)
                ? Results.Ok(new { problem = service.Problem, profile = pool.Current })
                : Results.Problem(service.Problem, statusCode: StatusCodes.Status502BadGateway);
        });
    }
}
