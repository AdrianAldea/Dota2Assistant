using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Coach;

/// <summary>
/// Background loop for live tips. Every 2 seconds during a match it hands the latest game state, the draft and the
/// current item suggestions to <see cref="LiveCoach"/>, which decides whether a tip is due. Tips appear on
/// /coach/tips, in the overlay and on the Items tab. Turned on and off with "Live tips" on the Settings tab.
/// </summary>
public sealed class LiveCoachService(
    LiveCoach coach,
    CoachOptions options,
    GameStateStore game,
    CurrentDraft draft,
    EnemyItemLog enemyItems,
    ItemSuggester items,
    DotaDataRepository data,
    TimeProvider clock,
    ILogger<LiveCoachService> log,
    FeatureSwitches? features = null) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    // A state older than this means Dota is paused in menus or closed: no tips about it.
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await StepAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // One bad state must not stop tips for the rest of the match.
                log.LogWarning(ex, "Live tip check failed");
            }
        }
    }

    private async Task StepAsync(CancellationToken ct)
    {
        var state = game.Current;
        if (state is null || !data.IsLoaded) return;
        if (game.ReceivedAt is not { } at || clock.GetUtcNow() - at > MaxAge) return;
        // Only while the match is running and not paused: pre-game is covered by the game plan.
        if (state.Map?.GameState != "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS" || state.Map.Paused == true) return;
        if (string.IsNullOrEmpty(state.Hero?.Name)) return;

        // The same suggestions the Items tab shows, so tips and suggestions agree.
        if (LiveGame.ItemRequest(state, draft.State, enemyItems) is not { } request) return;
        var suggestions = items.Suggest(request);
        if (suggestions is null) return;

        var context = new LiveContext(
            suggestions.Hero,
            suggestions.EnemyThreats,
            suggestions.Items,
            name => data.FindItem(name)?.Cost,
            EnemyItemNews(),
            LiveGame.Ultimate(state, data));

        // Checked every step, so the switch on the Settings tab works without a restart. Null = always on (tests).
        // While it's off the match is still followed, without tips: in-game questions use the Roshan kills.
        if (!(features?.IsOn(Feature.LiveTips) ?? options.LiveTips))
        {
            coach.Watch(state, context);
            return;
        }

        if (await coach.StepAsync(state, context, ct) is { } tip)
            log.LogInformation("Live tip at {Clock} ({Kind}): {Text}", LiveTipRules.Clock(tip.ClockTime), tip.Kind, tip.Text);
    }

    // Enemy items the overlay saw, with what they give the enemy and the 2 best answers (for the enemy item tip).
    private List<EnemyItemNews> EnemyItemNews() =>
    [
        .. enemyItems.All.Select(seen =>
        {
            var item = data.FindItem(seen.ItemKey);
            var threats = EnemyItemThreats.For(seen.ItemKey);
            var answers = threats
                .SelectMany(t => ItemRules.Answers.GetValueOrDefault(t) ?? [])
                .OrderByDescending(a => a.Weight)
                .Select(a => data.FindItem(a.ItemKey)?.DisplayName)
                .OfType<string>().Distinct().Take(2).ToList();
            return new EnemyItemNews(data.GetHero(seen.HeroId)?.LocalizedName ?? $"hero {seen.HeroId}",
                item?.DisplayName ?? seen.ItemKey, item?.Cost ?? 0, seen.FirstSeenClock,
                [.. threats.Select(ItemRules.Describe)], answers);
        }),
    ];
}
