namespace Dota2Assistant.Core.Eval;

/// <summary>What to test: which models, on which cases, and how.</summary>
public sealed record BenchPlan
{
    public required IReadOnlyList<string> Models { get; init; }

    /// <summary>Thinking on or off per run. Null = on for the game plan, review and hero pool, off for the rest.</summary>
    public bool? Think { get; init; }

    /// <summary>Ask each case this many times per model. More runs = steadier timings.</summary>
    public int Repeat { get; init; } = 1;

    /// <summary>
    /// Run each model once on a throwaway question before timing it, so the first case doesn't pay the loading time.
    /// </summary>
    public bool WarmUp { get; init; } = true;
}

/// <summary>
/// The test bench's main loop: every model answers every case, then every evaluator scores every answer.
/// Models run one after another, each fully, so only one model is loaded at a time (like in a real match).
/// </summary>
public sealed class EvalRunner(OllamaBench bench, IReadOnlyList<IEvaluator> evaluators)
{
    /// <summary>Called after each answer, for progress output.</summary>
    public event Action<BenchRun>? Answered;

    public static bool DefaultThink(string feature) =>
        feature is Features.Feature.GamePlan or Features.Feature.Reviews or Features.Feature.HeroPool;

    public async Task<List<BenchRun>> RunAsync(IReadOnlyList<EvalCase> cases, BenchPlan plan, CancellationToken ct)
    {
        var runs = new List<BenchRun>();
        foreach (var model in plan.Models)
        {
            if (plan.WarmUp && cases.Count > 0)
                await bench.RunAsync(cases[0] with { MaxTokens = 1 }, model, think: false, keepAlive: "10m", ct);

            for (var i = 0; i < cases.Count; i++)
            {
                for (var r = 0; r < plan.Repeat; r++)
                {
                    var c = cases[i];
                    var last = i == cases.Count - 1 && r == plan.Repeat - 1;
                    // Unload after this model's last case, so the next model gets the whole graphics card.
                    var run = await bench.RunAsync(c, model, plan.Think ?? DefaultThink(c.Feature), last ? "0" : "10m", ct);
                    if (run.Error is null)
                        run = run with { Scores = await ScoreAsync(c, run.Answer, ct) };
                    runs.Add(run);
                    Answered?.Invoke(run);
                }
            }
        }
        return runs;
    }

    private async Task<Dictionary<string, EvalScore>> ScoreAsync(EvalCase c, string answer, CancellationToken ct)
    {
        var scores = new Dictionary<string, EvalScore>();
        foreach (var evaluator in evaluators)
        {
            try
            {
                if (await evaluator.ScoreAsync(c, answer, ct) is { } score)
                    scores[evaluator.Name] = score;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One broken evaluator shouldn't throw away an hour of answers. 0 with the reason shows up in the report.
                scores[evaluator.Name] = new EvalScore(0, "error: " + ex.Message);
            }
        }
        return scores;
    }
}
