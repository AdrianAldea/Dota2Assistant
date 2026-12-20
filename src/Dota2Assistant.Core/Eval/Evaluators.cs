namespace Dota2Assistant.Core.Eval;

/// <summary>A score from 0 (bad) to 1 (perfect), and a short reason to show in the report.</summary>
public sealed record EvalScore(double Value, string Note = "");

/// <summary>
/// One way to score an answer. The test bench runs every evaluator on every answer and averages the scores per model.
/// Planned evaluators (see README, "Model test bench"):
///   1. Rules: checks <see cref="EvalCase.Expect"/> (must mention, must not mention, length, format). Free, instant.
///   2. AI judge: a bigger model grades the answer 1 to 5 against a checklist. Free with a local model.
///   3. You: a blind sheet with the model names hidden, to check that the AI judge agrees with you.
/// </summary>
public interface IEvaluator
{
    /// <summary>Short name for the report columns, e.g. "length".</summary>
    string Name { get; }

    /// <summary>Scores one answer. Return null when this evaluator has nothing to say about the case.</summary>
    Task<EvalScore?> ScoreAsync(EvalCase c, string answer, CancellationToken ct);
}

/// <summary>
/// Example evaluator, and the simplest useful one: is the answer short enough to read during a match?
/// Uses the case's own <see cref="EvalExpectations.MaxWords"/> when set, otherwise a default per feature.
/// Full score up to the limit, then it drops: twice the limit scores 0.
/// </summary>
public sealed class LengthEvaluator : IEvaluator
{
    public string Name => "length";

    /// <summary>Default word limits. Live tips are read mid-fight; a review is read after the game.</summary>
    public static int? DefaultMaxWords(string feature) => feature switch
    {
        Features.Feature.LiveTips => 30,
        Features.Feature.Ask => 60,
        Features.Feature.Why => 80,
        Features.Feature.SmartItems => 80,
        Features.Feature.CoachExplain => 120,
        Features.Feature.GamePlan => 250,
        _ => null, // Reviews and the hero pool: length is not the problem there.
    };

    public Task<EvalScore?> ScoreAsync(EvalCase c, string answer, CancellationToken ct)
    {
        if ((c.Expect.MaxWords ?? DefaultMaxWords(c.Feature)) is not { } limit)
            return Task.FromResult<EvalScore?>(null);

        var words = answer.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var value = words <= limit ? 1.0 : Math.Max(0, 1.0 - (words - limit) / (double)limit);
        return Task.FromResult<EvalScore?>(new EvalScore(Math.Round(value, 2), $"{words}/{limit} words"));
    }
}
