using System.Collections.Concurrent;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Coach;

/// <summary>A match waiting to be reviewed, and where it stands. Shown on the Reviews tab.</summary>
public sealed record PendingReview(ReviewTarget Target, DateTimeOffset EndedAt)
{
    public DateTimeOffset NextTry { get; set; }
    public string Status { get; set; } = "Waiting for OpenDota to get the match";

    /// <summary>True once OpenDota was asked to parse the replay: asking again on every retry only adds load.</summary>
    public bool ParseRequested { get; set; }
}

/// <summary>
/// Reviews your matches by itself. When Dota reports the post-game screen, the match is queued. OpenDota needs a few
/// minutes to get it, and longer to parse the replay (which adds deaths by hero, last hits per minute and item timings),
/// so it is tried every few minutes: with the detailed stats once parsed, or with basic stats after 20 minutes.
/// Turned on and off with "Match reviews" on the Settings tab. While it's off nothing is queued or tried; matches already
/// queued wait, and are tried again once it's back on.
/// </summary>
public sealed class PostMatchReviewService(
    MatchReviewer reviewer,
    ICoachLlm llm,
    CoachOptions options,
    GameStateStore game,
    DotaDataRepository data,
    TimeProvider clock,
    ILogger<PostMatchReviewService> log,
    FeatureSwitches? features = null) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FirstTry = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(3);
    // After this, review with basic stats rather than keep waiting for the replay to be parsed.
    private static readonly TimeSpan WaitForParse = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(60);

    private readonly ConcurrentDictionary<long, PendingReview> _pending = new();
    private readonly HashSet<long> _seen = [];

    /// <summary>Matches still waiting, for the Reviews tab.</summary>
    public IReadOnlyList<PendingReview> Pending => [.. _pending.Values.OrderBy(p => p.EndedAt)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // E.g. Claude chosen without an API key. Asking anyway would fail after every match.
        if (!llm.IsConfigured)
        {
            log.LogWarning("Automatic match reviews are off: the coach isn't set up. {Hint}", llm.SetupHint);
            return;
        }

        using var timer = new PeriodicTimer(CheckEvery, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // Checked every time, so the Settings tab's switch works without a restart. Null = always on (tests).
                if (!(features?.IsOn(Feature.Reviews) ?? options.AutoReview)) continue;
                QueueFinishedMatch();
                foreach (var pending in _pending.Values.Where(p => p.NextTry <= clock.GetUtcNow()).ToList())
                    await TryAsync(pending, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // An error that escapes a background service stops the whole assistant, so none may escape.
                log.LogError(ex, "Automatic review check failed");
            }
        }
    }

    // Dota shows the post-game screen with the match id: that's when a match is queued, once.
    private void QueueFinishedMatch()
    {
        var state = game.Current;
        if (state?.Map?.GameState != "DOTA_GAMERULES_STATE_POST_GAME") return;
        if (!long.TryParse(state.Map.Matchid, out var matchId) || matchId == 0 || !_seen.Add(matchId)) return;

        var now = clock.GetUtcNow();
        var target = new ReviewTarget(matchId, state.Player?.Steamid, state.Hero?.Name);
        _pending[matchId] = new PendingReview(target, now) { NextTry = now + FirstTry };
        log.LogInformation("Match {MatchId} ended; it will be reviewed once OpenDota has it", matchId);
    }

    private async Task TryAsync(PendingReview pending, CancellationToken ct)
    {
        var id = pending.Target.MatchId;
        var waited = clock.GetUtcNow() - pending.EndedAt;
        if (waited > GiveUpAfter || !data.IsLoaded && waited > WaitForParse)
        {
            _pending.TryRemove(id, out _);
            log.LogWarning("Gave up reviewing match {MatchId}: {Status}", id, pending.Status);
            return;
        }

        try
        {
            var result = await reviewer.ReviewAsync(pending.Target, acceptUnparsed: waited > WaitForParse, ct,
                requestParse: !pending.ParseRequested);
            switch (result.Status)
            {
                case ReviewStatus.Done:
                    _pending.TryRemove(id, out _);
                    log.LogInformation("Reviewed match {MatchId}", id);
                    return;
                case ReviewStatus.PlayerNotFound:
                    _pending.TryRemove(id, out _);
                    log.LogWarning("Match {MatchId}: you were not found in it (private match data and unknown hero?)", id);
                    return;
                case ReviewStatus.WaitingForParse:
                    pending.ParseRequested = true;
                    pending.Status = "Waiting for OpenDota to parse the replay";
                    break;
                default:
                    pending.Status = "Waiting for OpenDota to get the match";
                    break;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Network errors, timeouts, but also an odd OpenDota answer or a locked reviews file: retry later.
            pending.Status = "Last try failed: " + ex.Message;
            log.LogWarning("Review of match {MatchId} failed, will retry: {Error}", id, ex.Message);
        }

        pending.NextTry = clock.GetUtcNow() + RetryEvery;
    }
}
