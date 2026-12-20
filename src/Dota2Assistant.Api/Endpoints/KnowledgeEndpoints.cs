using Dota2Assistant.Api.Knowledge;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Knowledge;
using Dota2Assistant.Core.Stratz;

namespace Dota2Assistant.Api.Endpoints;

/// <summary>
/// The knowledge index (RAG) from outside: its status, a rebuild, and a search you can try in the browser to see what
/// the coach would be given, e.g. http://localhost:5050/knowledge/search?q=who+wins+the+lane&amp;heroes=Axe,Lion
/// </summary>
public static class KnowledgeEndpoints
{
    public static void MapKnowledgeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/knowledge/status", (KnowledgeService knowledge, StratzOptions stratz, IEmbedder embedder,
            KnowledgeStore store, FeatureSwitches features) =>
        {
            var info = knowledge.StratzInfo;
            return new
            {
                On = features.IsOn(Feature.Knowledge),
                TokenSet = stratz.HasToken,
                Bracket = StratzOptions.Describe(stratz.BracketOrNull),
                EmbedModel = embedder.Model,
                Notes = info?.Chunks ?? 0,
                BuiltAt = info?.BuiltAt,
                BuiltFor = info?.Detail,
                BuiltWith = info?.Model,
                NeedsRebuild = knowledge.NeedsRebuild,
                Rebuilding = knowledge.IsRebuilding,
                knowledge.Progress,
                knowledge.LastError,
                store.Path,
            };
        });

        app.MapPost("/knowledge/rebuild", (KnowledgeService knowledge, StratzOptions stratz, DotaDataRepository data, FeatureSwitches features) =>
        {
            if (FeatureEndpoints.Off(features, Feature.Knowledge) is { } off) return off;
            if (!stratz.HasToken)
                return Results.BadRequest(new { message = "Set your STRATZ token first: get one at https://stratz.com/api, then run dotnet user-secrets set \"Stratz:Token\" \"<token>\" in src/Dota2Assistant.Api." });
            if (!data.IsLoaded)
                return Results.Problem("Hero data is still downloading. Check /data/status.", statusCode: StatusCodes.Status503ServiceUnavailable);
            return knowledge.TryStartRebuild()
                ? Results.Accepted("/knowledge/status", new { message = "Rebuilding. Follow it at /knowledge/status." })
                : Results.Conflict(new { message = "A rebuild is already running. Follow it at /knowledge/status." });
        });

        app.MapGet("/knowledge/search", async (string? q, string? heroes, int? top, KnowledgeRetriever retriever,
            DotaDataRepository data, FeatureSwitches features, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.Knowledge) is { } off) return off;
            if (string.IsNullOrWhiteSpace(q))
                return Results.BadRequest(new { message = "Add a question: /knowledge/search?q=who+counters+axe" });
            if (!retriever.HasNotes)
                return Results.Ok(new { message = "The index is empty. Set a STRATZ token and POST /knowledge/rebuild.", hits = Array.Empty<object>() });

            var heroIds = (heroes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => data.Resolve(n)?.Id).OfType<int>().ToList();
            try
            {
                var hits = await retriever.SearchAsync(q, heroIds, ct, Math.Clamp(top ?? 5, 1, 20));
                return Results.Ok(new
                {
                    message = (string?)null,
                    hits = hits.Select(h => new { h.Chunk.Title, Score = Math.Round(h.Score, 3), h.Chunk.Text }),
                });
            }
            catch (HttpRequestException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });
    }
}
