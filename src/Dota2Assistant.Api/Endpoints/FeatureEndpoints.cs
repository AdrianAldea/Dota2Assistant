using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Api.Endpoints;

/// <summary>
/// The on/off switch for each feature, used by the Settings tab on the draft page and by the overlay.
/// GET /features lists them; PUT /features/{key} with {"on": false} turns one off.
/// </summary>
public static class FeatureEndpoints
{
    /// <summary>Body of PUT /features/{key}.</summary>
    public sealed record FeatureChange(bool On);

    public static void MapFeatureEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/features", (FeatureSwitches features) =>
        {
            var on = features.Snapshot();
            return FeatureSwitches.All.Select(f => new { f.Key, f.Name, f.Description, On = on[f.Key] });
        });

        app.MapPut("/features/{key}", (string key, FeatureChange change, FeatureSwitches features, ILogger<FeatureSwitches> log) =>
        {
            if (!features.Set(key, change.On))
                return Results.NotFound(new { message = $"Unknown feature '{key}'." });
            log.LogInformation("{Feature} turned {State}", FeatureSwitches.NameOf(key), change.On ? "on" : "off");
            return Results.Ok(new { key, on = change.On });
        });
    }

    /// <summary>
    /// The answer for a feature that is turned off: 403 with a message the pages show as they show any other error.
    /// Null when the feature is on, so endpoints can write <c>if (Off(features, Feature.X) is { } off) return off;</c>.
    /// </summary>
    public static IResult? Off(FeatureSwitches features, string key) =>
        features.IsOn(key)
            ? null
            : Results.Problem($"{FeatureSwitches.NameOf(key)} is turned off. Turn it on in the Settings tab of the draft page.",
                statusCode: StatusCodes.Status403Forbidden);
}
