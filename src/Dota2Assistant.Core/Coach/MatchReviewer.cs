using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Coach;

/// <summary>Outcome of one review attempt.</summary>
public enum ReviewStatus
{
    /// <summary>The review was written and saved.</summary>
    Done,

    /// <summary>OpenDota doesn't have the match yet. Try again in a few minutes.</summary>
    NotOnOpenDota,

    /// <summary>The match is there but not parsed yet; a parse was requested. Try again in a few minutes.</summary>
    WaitingForParse,

    /// <summary>The player wasn't found in the match (wrong Steam id or hero).</summary>
    PlayerNotFound,
}

public sealed record ReviewResult(ReviewStatus Status, MatchReviewRecord? Review = null);

/// <summary>
/// Reviews one match: downloads it from OpenDota, collects the facts about you, has the model write
/// 3 to 5 concrete points (with your earlier reviews as context, to spot habits), and saves the review.
/// </summary>
public sealed class MatchReviewer(OpenDotaClient openDota, MatchFactsBuilder builder, ReviewStore store, ICoachLlm llm, TimeProvider clock)
{
    /// <param name="acceptUnparsed">
    /// True = review from basic stats if the replay isn't parsed yet. False = ask OpenDota to parse it and return
    /// <see cref="ReviewStatus.WaitingForParse"/>, so a later call gets the detailed stats.
    /// </param>
    /// <param name="requestParse">False when a parse was already requested for this match, so it isn't asked again.</param>
    /// <exception cref="HttpRequestException">OpenDota or the model failed.</exception>
    public async Task<ReviewResult> ReviewAsync(ReviewTarget target, bool acceptUnparsed, CancellationToken ct, bool requestParse = true)
    {
        var match = await openDota.GetMatchAsync(target.MatchId, ct);
        if (match is null || match.Players.Count == 0)
            return new ReviewResult(ReviewStatus.NotOnOpenDota);

        if (!match.IsParsed && !acceptUnparsed)
        {
            if (requestParse)
                await openDota.RequestParseAsync(target.MatchId, ct);
            return new ReviewResult(ReviewStatus.WaitingForParse);
        }

        var facts = builder.Build(match, target);
        if (facts is null)
            return new ReviewResult(ReviewStatus.PlayerNotFound);

        var earlier = await store.LoadAsync(ct);
        var text = await llm.AskAsync(CoachPrompts.ReviewSystem, CoachPrompts.ForReview(facts, earlier), ct, llm.Smart);

        var review = new MatchReviewRecord
        {
            MatchId = match.MatchId,
            Hero = facts.Hero,
            Won = facts.Won,
            PlayedAt = DateTimeOffset.FromUnixTimeSeconds(match.StartTime),
            ReviewedAt = clock.GetUtcNow(),
            // Keep only the answer lines; small models sometimes add an intro sentence.
            Text = string.Join("\n", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            Model = llm.Smart.Model,
            Parsed = facts.Parsed,
            Facts = [.. facts.Lines],
        };
        await store.SaveAsync(review, ct);
        return new ReviewResult(ReviewStatus.Done, review);
    }
}
