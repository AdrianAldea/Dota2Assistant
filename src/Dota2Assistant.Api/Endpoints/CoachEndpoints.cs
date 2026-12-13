using System.Collections.Concurrent;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Endpoints;

/// <summary>
/// Claude-written explanations of the suggestions. Only called when you click "Ask Claude",
/// and identical questions are answered from a small in-memory cache, so it costs almost nothing.
/// </summary>
public static class CoachEndpoints
{
    private static readonly ConcurrentDictionary<string, string> Cache = new();
    private const int MaxCacheEntries = 200;

    public static void MapCoachEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/coach/status", (ClaudeClient claude) => new { configured = claude.IsConfigured, model = claude.Model });

        app.MapPost("/coach/draft", async (DraftRequest request, PickSuggester suggester, DotaDataRepository data,
            ClaudeClient claude, ILogger<ClaudeClient> log, CancellationToken ct) =>
        {
            if (Unavailable(data, claude) is { } problem) return problem;

            var suggestion = suggester.Suggest(request with { Top = 5 });
            if (suggestion.Enemies.Count == 0)
                return Results.BadRequest(new { message = "Add at least one enemy hero first." });

            return await AskAsync(claude, CoachPrompts.ForDraft(suggestion), log, ct);
        });

        app.MapGet("/coach/items", async (ItemSuggester suggester, DotaDataRepository data, GameStateStore game,
            CurrentDraft draft, ClaudeClient claude, ILogger<ClaudeClient> log, CancellationToken ct) =>
        {
            if (Unavailable(data, claude) is { } problem) return problem;

            var state = game.Current;
            if (string.IsNullOrEmpty(state?.Hero?.Name))
                return Results.NotFound(new { message = "No hero yet. Pick a hero in Dota 2 first." });

            // Gold changes every second; rounding it down lets the cache answer the same situation again.
            var suggestion = suggester.Suggest(new ItemRequest
            {
                Hero = state.Hero.Name,
                Gold = (state.Player?.Gold ?? 0) / 250 * 250,
                GameTime = state.Map?.ClockTime ?? 0,
                OwnedItems = state.Items?.Values.Where(i => !i.IsEmpty).Select(i => i.Name!).ToList() ?? [],
                Enemies = draft.State.Enemies,
                Top = 6,
            });
            if (suggestion is null)
                return Results.NotFound(new { message = $"Unknown hero '{state.Hero.Name}'" });

            return await AskAsync(claude, CoachPrompts.ForItems(suggestion), log, ct);
        });
    }

    private static IResult? Unavailable(DotaDataRepository data, ClaudeClient claude)
    {
        if (!claude.IsConfigured)
            return Results.Problem(
                "No Anthropic API key. Run: dotnet user-secrets set \"Anthropic:ApiKey\" \"sk-ant-...\" --project src/Dota2Assistant.Api " +
                "(or set the ANTHROPIC_API_KEY environment variable) and restart.",
                statusCode: StatusCodes.Status503ServiceUnavailable);

        return data.IsLoaded
            ? null
            : Results.Problem("Hero data is still downloading. Check /data/status.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> AskAsync(ClaudeClient claude, string prompt, ILogger log, CancellationToken ct)
    {
        if (Cache.TryGetValue(prompt, out var cached))
            return Results.Ok(new { text = cached, model = claude.Model, cached = true });

        try
        {
            var text = await claude.AskAsync(CoachPrompts.System, prompt, ct);
            if (Cache.Count >= MaxCacheEntries) Cache.Clear();
            Cache[prompt] = text;
            return Results.Ok(new { text, model = claude.Model, cached = false });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { InnerException: TimeoutException })
        {
            log.LogWarning("Claude request failed: {Error}", ex.Message);
            return Results.Problem($"Claude request failed: {ex.Message}", statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
