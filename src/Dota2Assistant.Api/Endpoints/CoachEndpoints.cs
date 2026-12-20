using Microsoft.AspNetCore.Http.HttpResults;
using Dota2Assistant.Api.Coach;
using Dota2Assistant.Api.Knowledge;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.OpenDota;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Endpoints;

/// <summary>
/// AI-written explanations of the suggestions, from a local Ollama model or Claude. Only called when you click "Ask the coach",
/// The game plan is the exception: the overlay asks for it by itself during strategy time.
/// Identical questions are answered from a small in-memory cache, so repeated questions are instant and free.
/// </summary>
public static class CoachEndpoints
{

    public static void MapCoachEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/coach/status", (ICoachLlm coach) => new
        {
            provider = coach.Provider,
            configured = coach.IsConfigured,
            model = coach.Fast.Model,
            plan_model = coach.Smart.Model,
        });

        app.MapPost("/coach/draft", async (DraftRequest request, PickSuggester suggester, DotaDataRepository data,
            ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features, ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.CoachExplain) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;

            var suggestion = suggester.Suggest(request with { Top = 5 });
            if (suggestion.Enemies.Count == 0)
                return Results.BadRequest(new { message = "Add at least one enemy hero first." });

            return await AskAsync(cache, coach, CoachPrompts.ForDraft(suggestion), log, ct);
        });

        app.MapGet("/coach/items", async (ItemSuggester suggester, DotaDataRepository data, GameStateStore game,
            CurrentDraft draft, EnemyItemLog enemyItems, ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features,
            ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.CoachExplain) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;

            var state = game.Current;
            if (string.IsNullOrEmpty(state?.Hero?.Name))
                return Results.NotFound(new { message = "No hero yet. Pick a hero in Dota 2 first." });

            // Gold changes every second; rounding it down lets the cache answer the same situation again.
            var suggestion = suggester.Suggest(LiveGame.ItemRequest(state, draft.State, enemyItems, goldStep: 250)!);
            if (suggestion is null)
                return Results.NotFound(new { message = $"Unknown hero '{state.Hero.Name}'" });

            return await AskAsync(cache, coach, CoachPrompts.ForItems(suggestion), log, ct);
        });

        // Live tips given in this match, newest last. The overlay and the Items tab poll this.
        app.MapGet("/coach/tips", (LiveTipFeed feed, LiveCoach live, FeatureSwitches features) => new
        {
            enabled = features.IsOn(Feature.LiveTips),
            roshanKills = live.RoshanKills.Order().Select(LiveTipRules.Clock),
            tips = feed.All.Select(t => new
            {
                t.At,
                Clock = LiveTipRules.Clock(t.ClockTime),
                t.Kind,
                t.Text,
                t.FromModel,
            }),
        });

        // The coach's top 3 next items for this exact game, chosen from the rule-based list.
        // The first call for a situation returns 202 (pending) at once and asks the model in the background,
        // so the overlay never waits; it shows the rules' list until the coach's answer is ready.
        app.MapGet("/coach/items/smart", (ItemSuggester suggester, DotaDataRepository data, GameStateStore game,
            CurrentDraft draft, EnemyItemLog enemyItems, ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features) =>
        {
            if (FeatureEndpoints.Off(features, Feature.SmartItems) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;
            var state = game.Current;
            if (string.IsNullOrEmpty(state?.Hero?.Name))
                return Results.NotFound(new { message = "No hero yet. Pick a hero in Dota 2 first." });

            var gold = state.Player?.Gold ?? 0;
            // Gold rounded down to 1,000: the ranking only changes with big gold swings, so the cache answers in between.
            var request = LiveGame.ItemRequest(state, draft.State, enemyItems, goldStep: 1000, top: SmartItems.Candidates)!;
            if (suggester.Suggest(request) is not { Items.Count: > 0 } suggestions)
                return Results.NotFound(new { message = "No item suggestions right now." });

            // Facts without exact clock, gold, K/D/A or health: those change every second and would defeat the cache.
            // The clock goes in 5-minute steps; level, items owned and enemies are what decide the ranking.
            var facts = GameQuestion.Facts(
                state with { Map = state.Map is null ? null : new() { ClockTime = (state.Map.ClockTime ?? 0) / 300 * 300 }, Player = null,
                             Hero = state.Hero with { HealthPercent = null } },
                suggestions with { Items = [] }, [], [], [], name => data.FindItem(name)?.DisplayName ?? name.Replace("item_", ""));
            var prompt = SmartItems.Prompt(facts, suggestions.Items);

            var task = Cached(cache, coach, SmartItems.System, prompt, coach.Fast);
            if (!task.IsCompleted)
                return Results.Accepted(value: new { pending = true });
            if (!task.IsCompletedSuccessfully)
                return Results.Problem($"{coach.Provider} request failed: {task.Exception?.GetBaseException().Message}",
                    statusCode: StatusCodes.Status502BadGateway);

            // Affordability uses the exact gold, not the rounded one.
            var picks = SmartItems.Parse(task.Result, suggestions.Items);
            return Results.Ok(new
            {
                model = coach.Fast.Model,
                items = picks.Select(p => new
                {
                    p.Item.Key,
                    p.Item.Name,
                    p.Item.Cost,
                    p.Item.RemainingCost,
                    CanAfford = p.Item.RemainingCost <= gold,
                    p.Reason,
                }),
            });
        });

        // A question during the match (overlay hotkey or the Items tab), answered from the live game.
        app.MapPost("/coach/ask", async (AskRequest request, ItemSuggester suggester, DotaDataRepository data,
            GameStateStore game, CurrentDraft draft, EnemyItemLog enemyItems, LiveCoach live, LiveTipFeed tips, KnowledgeService knowledge,
            ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features, ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.Ask) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;
            if (string.IsNullOrWhiteSpace(request.Question))
                return Results.BadRequest(new { message = "Type a question first." });
            if (request.Question.Length > 300)
                return Results.BadRequest(new { message = "Keep the question under 300 characters." });

            var state = game.Current;
            // Same suggestions as the Items tab. Gold is rounded so the same question in the same situation hits the cache.
            var items = LiveGame.ItemRequest(state, draft.State, enemyItems, goldStep: 100) is { } itemRequest
                ? suggester.Suggest(itemRequest)
                : null;
            var allies = draft.State.Allies.Select(a => data.Resolve(a)?.LocalizedName).OfType<string>().ToList();

            var facts = GameQuestion.Facts(state, items, allies, live.RoshanKills, tips.All,
                name => data.FindItem(name)?.DisplayName ?? name.Replace("item_", ""),
                enemyItems.Describe(id => data.GetHero(id)?.LocalizedName, key => data.FindItem(key)?.DisplayName));
            // RAG: the question itself is the search, limited to the heroes in this game.
            var heroes = new[] { state?.Hero?.Name }.Concat(draft.State.Allies).Concat(draft.State.Enemies).OfType<string>();
            var notes = await knowledge.NotesForAsync(request.Question, heroes, ct);
            return await AskAsync(cache, coach, CoachPrompts.ForQuestion(request.Question, facts, notes), log, ct, CoachPrompts.AskSystem);
        });

        // "Why?" on a pick suggestion: the abilities or items behind the matchup numbers. Cached per hero and enemies.
        app.MapPost("/coach/why/pick", async (WhyPickRequest request, GamePlanBuilder builder, DotaDataRepository data,
            KnowledgeService knowledge, ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features, ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.Why) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;
            if (builder.Matchups(request.Hero, request.Enemies) is not { } m)
                return Results.NotFound(new { message = $"Unknown hero '{request.Hero}'" });
            if (m.Enemies.Count == 0)
                return Results.BadRequest(new { message = "Add at least one enemy hero first." });

            var enemyNames = m.Enemies.Select(e => e.Hero.Name).ToList();
            var notes = await knowledge.NotesForAsync(
                $"{m.Hero.Name} against {string.Join(", ", enemyNames)}: who counters whom", enemyNames.Prepend(m.Hero.Name), ct);
            return await AskAsync(cache, coach, CoachPrompts.ForWhyPick(m.Hero, m.Pick, m.Enemies, notes), log, ct, CoachPrompts.WhySystem);
        });

        // "Why?" on an item suggestion, for your hero (from Dota, or given) and the saved enemies.
        app.MapPost("/coach/why/item", async (WhyItemRequest request, ItemSuggester suggester, DotaDataRepository data,
            GameStateStore game, CurrentDraft draft, EnemyItemLog enemyItems, ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features,
            ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.Why) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;
            var hero = request.Hero ?? game.Current?.Hero?.Name;
            if (string.IsNullOrWhiteSpace(hero))
                return Results.NotFound(new { message = "No hero yet. Pick a hero in Dota 2 first." });

            // Same stage and enemies as the Items tab, so the reasons match what you see. Gold doesn't change the reasons.
            var suggestions = suggester.Suggest(new ItemRequest
            {
                Hero = hero,
                GameTime = game.Current?.Map?.ClockTime ?? 0,
                Enemies = request.Enemies is { Count: > 0 } e ? e : draft.State.Enemies,
                EnemyItems = enemyItems.ForSuggester(),
                Top = 20,
            });
            if (suggestions is null)
                return Results.NotFound(new { message = $"Unknown hero '{hero}'" });

            var key = request.Item.Replace("item_", "");
            var item = suggestions.Items.FirstOrDefault(i => i.Key == key)
                       ?? (data.FindItem(key) is { } found ? new ItemSuggestion(found.Key, found.DisplayName, found.Cost, found.Cost, false, 0, []) : null);
            if (item is null)
                return Results.NotFound(new { message = $"Unknown item '{request.Item}'" });

            return await AskAsync(cache, coach, CoachPrompts.ForWhyItem(suggestions.Hero, item, suggestions.EnemyThreats), log, ct, CoachPrompts.WhySystem);
        });

        // Your match reviews, newest first, and the matches still waiting for OpenDota.
        // The coach's read of your hero pool: strengths by role, heroes to play more or less, and a gap to fill.
        // Uses the stronger model; cached until the pool changes (it refreshes once a day).
        app.MapPost("/coach/profile", async (HeroPool pool, DotaDataRepository data, ICoachLlm coach, CoachAnswerCache cache,
            FeatureSwitches features, ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            // Needs both: it's an "Ask the coach" button, about the hero pool.
            if ((FeatureEndpoints.Off(features, Feature.HeroPool) ?? FeatureEndpoints.Off(features, Feature.CoachExplain)) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;
            if (pool.Current is not { Heroes.Count: > 0 } profile)
                return Results.NotFound(new { message = "No hero pool yet. Open the Profile tab and refresh it first." });

            // The pool's own update time, not now: "last played 3 days ago" must not change the prompt every day it's asked.
            return await AskAsync(cache, coach, HeroPoolPrompts.ForProfile(profile, profile.UpdatedAt), log, ct,
                HeroPoolPrompts.System, coach.Smart);
        });

        app.MapGet("/coach/reviews", async (ReviewStore store, PostMatchReviewService auto, CancellationToken ct) => new
        {
            pending = auto.Pending.Select(p => new { p.Target.MatchId, p.Status, p.EndedAt }),
            reviews = await store.LoadAsync(ct),
        });

        // Review a match now. Without a body: the last match Dota reported, with your Steam id and hero from Dota.
        app.MapPost("/coach/review", async (ReviewRequest? request, MatchReviewer reviewer, OpenDotaClient openDota,
            DotaDataRepository data, GameStateStore game, ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features,
            ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.Reviews) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;

            var state = game.Current;
            var matchId = request?.MatchId ?? (long.TryParse(state?.Map?.Matchid, out var id) ? id : 0);
            if (matchId <= 0)
                return Results.BadRequest(new { message = "Enter a match id, or play a match with the assistant running." });

            // The Steam id and hero only help when they belong to this match; for another match id, ask for them.
            var target = new ReviewTarget(matchId,
                request?.SteamId ?? state?.Player?.Steamid,
                request?.Hero ?? (request?.MatchId is null ? state?.Hero?.Name : null));

            try
            {
                var result = await reviewer.ReviewAsync(target, acceptUnparsed: true, ct);
                if (result.Status == ReviewStatus.NotOnOpenDota)
                    return Results.NotFound(new { message = $"OpenDota doesn't have match {matchId} yet. It usually appears a few minutes after the game." });
                if (result.Status == ReviewStatus.PlayerNotFound)
                    return Results.NotFound(new { message = "You weren't found in that match. Enter your hero, or turn on Expose Public Match Data in Dota's settings." });

                // Basic stats only: ask OpenDota to parse the replay, so reviewing again in a few minutes gives more detail.
                if (result.Review is { Parsed: false })
                    _ = openDota.RequestParseAsync(matchId, CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
                return Results.Ok(result.Review);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Review of match {MatchId} failed: {Error}", matchId, ex.Message);
                return Results.Problem($"Review failed: {ex.Message}", statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // Pre-game plan for your hero against this draft, from the stronger model.
        // Missing fields come from Dota 2 (your hero) and the saved draft (teammates, enemies).
        app.MapPost("/coach/plan", async (GamePlanRequest? request, GamePlanBuilder builder, DotaDataRepository data,
            GameStateStore game, CurrentDraft draft, KnowledgeService knowledge, ICoachLlm coach, CoachAnswerCache cache, FeatureSwitches features,
            ILogger<ICoachLlm> log, CancellationToken ct) =>
        {
            if (FeatureEndpoints.Off(features, Feature.GamePlan) is { } off) return off;
            if (Unavailable(data, coach) is { } problem) return problem;

            // The overlay sends an empty body: everything then comes from the live game and the saved draft.
            request ??= new GamePlanRequest();
            var hero = string.IsNullOrWhiteSpace(request.Hero) ? game.Current?.Hero?.Name : request.Hero;
            if (string.IsNullOrWhiteSpace(hero))
                return Results.BadRequest(new { message = "Choose your hero first, or pick one in Dota 2." });

            var enemies = request.Enemies.Count > 0 ? request.Enemies : draft.State.Enemies;
            var allies = request.Allies.Count > 0 ? request.Allies : draft.State.Allies;
            var facts = builder.Build(hero, allies, enemies);
            if (facts is null)
                return Results.NotFound(new { message = $"Unknown hero '{hero}'" });
            if (facts.Enemies.Count == 0)
                return Results.BadRequest(new { message = "Add at least one enemy hero first." });

            // RAG: find the notes about my hero and the enemies: who wins the lane, who counters whom.
            var enemyNames = facts.Enemies.Select(e => e.Hero.Name).ToList();
            var notes = await knowledge.NotesForAsync(
                $"{facts.Me.Name} against {string.Join(", ", enemyNames)}: laning stage and matchups", enemyNames.Prepend(facts.Me.Name), ct);
            var result = await AskAsync(cache, coach, CoachPrompts.ForPlan(facts, notes), log, ct, CoachPrompts.PlanSystem, coach.Smart);
            // Errors (model not running, etc.) are passed through unchanged.
            if (result is not Ok<CoachAnswer> { Value: { } answer })
                return result;

            // Sections are pre-split so the pages can show each part on its own line with its label.
            return Results.Ok(new
            {
                answer.Text,
                answer.Model,
                answer.Cached,
                Hero = facts.Me.Name,
                Enemies = facts.Enemies.Select(e => e.Hero.Name),
                Sections = CoachPrompts.ParsePlan(answer.Text).Select(s => new { s.Label, s.Text }),
            });
        });
    }

    /// <summary>Body of POST /coach/ask.</summary>
    public sealed record AskRequest(string Question);

    /// <summary>Body of POST /coach/why/pick: the suggested hero and the enemies, any name form.</summary>
    public sealed record WhyPickRequest(string Hero, List<string> Enemies);

    /// <summary>Body of POST /coach/why/item: the item key (blink or item_blink); hero and enemies default to the live game and draft.</summary>
    public sealed record WhyItemRequest(string Item, string? Hero, List<string>? Enemies);

    /// <summary>Body of POST /coach/review. Every field is optional.</summary>
    public sealed record ReviewRequest(long? MatchId, string? SteamId, string? Hero);

    /// <summary>One answer from the coach. Cached = answered from memory without asking the model again.</summary>
    public sealed record CoachAnswer(string Text, string Model, bool Cached);

    /// <summary>
    /// The cached or running answer for this prompt, starting it when there is none. Unlike AskAsync it never waits,
    /// for callers that poll. A failed answer is dropped from the cache once it has been seen, so the next poll retries.
    /// </summary>
    private static Task<string> Cached(CoachAnswerCache cache, ICoachLlm coach, string system, string prompt, LlmCall call)
    {
        var key = call.Model + "\n" + system + "\n" + prompt;
        if (cache.Answers.Count >= CoachAnswerCache.MaxEntries) cache.Answers.Clear();
        var task = cache.Answers.GetOrAdd(key, _ => coach.AskAsync(system, prompt, CancellationToken.None, call));
        if (task.IsFaulted || task.IsCanceled)
            cache.Answers.TryRemove(new KeyValuePair<string, Task<string>>(key, task));
        return task;
    }

    /// <summary>Returns an error to show on the page when the coach can't answer yet, or null when it can.</summary>
    private static IResult? Unavailable(DotaDataRepository data, ICoachLlm coach)
    {
        if (!coach.IsConfigured)
            return Results.Problem(coach.SetupHint, statusCode: StatusCodes.Status503ServiceUnavailable);

        return data.IsLoaded
            ? null
            : Results.Problem("Hero data is still downloading. Check /data/status.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// Asks the coach, or answers from the cache. <paramref name="system"/> defaults to the short-tip prompt and
    /// <paramref name="call"/> to the quick model. Model errors become a 502 with the reason, for the page to show.
    /// </summary>
    private static async Task<IResult> AskAsync(CoachAnswerCache cache, ICoachLlm coach, string prompt, ILogger log, CancellationToken ct,
        string? system = null, LlmCall? call = null)
    {
        call ??= coach.Fast;
        system ??= CoachPrompts.System;

        // Same model, instructions and facts = same answer.
        var key = call.Model + "\n" + system + "\n" + prompt;

        if (cache.Answers.TryGetValue(key, out var existing) && existing.IsCompletedSuccessfully)
            return TypedResults.Ok(new CoachAnswer(existing.Result, call.Model, Cached: true));

        // Keeps memory bounded. Clearing everything is fine: answers are cheap to get again.
        if (cache.Answers.Count >= CoachAnswerCache.MaxEntries) cache.Answers.Clear();
        // Not tied to this request's cancellation: another caller may be waiting on the same answer.
        var task = cache.Answers.GetOrAdd(key, _ => coach.AskAsync(system, prompt, CancellationToken.None, call));

        try
        {
            var text = await task.WaitAsync(ct);
            return TypedResults.Ok(new CoachAnswer(text, call.Model, Cached: false));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Not only network errors: an odd answer (bad JSON, refusal) must show a readable message, not a bare 500.
            log.LogWarning("{Provider} request failed: {Error}", coach.Provider, ex.Message);
            return Results.Problem($"{coach.Provider} request failed: {ex.Message}", statusCode: StatusCodes.Status502BadGateway);
        }
        finally
        {
            // Failed answers are not kept, so the next click tries again.
            if (task.IsFaulted || task.IsCanceled)
                cache.Answers.TryRemove(new KeyValuePair<string, Task<string>>(key, task));
        }
    }
}

/// <summary>
/// The coach's answers, keyed by model + instructions + facts: the same question in the same situation is answered at
/// once and for free. Holds the running request too, so the overlay polling every 2 seconds never starts a second one.
/// A singleton service (it used to be a static field, which leaked answers between test runs and couldn't be cleared).
/// </summary>
public sealed class CoachAnswerCache
{
    public const int MaxEntries = 200;

    public System.Collections.Concurrent.ConcurrentDictionary<string, Task<string>> Answers { get; } = new();
}
