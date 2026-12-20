using System.Globalization;
using System.Text;

namespace Dota2Assistant.Core.Eval;

/// <summary>One line of the summary: how one model did on one feature.</summary>
public sealed record ModelSummary(
    string Model, string Feature, int Answers, int Failures,
    double MedianSeconds, double MedianTokensPerSecond, double? MinGpuShare,
    IReadOnlyDictionary<string, double> MeanScores);

/// <summary>Turns the bench's runs into a summary table, a CSV of every run, and a side-by-side answers file.</summary>
public static class EvalReport
{
    public static List<ModelSummary> Summarize(IEnumerable<BenchRun> runs) => runs
        .GroupBy(r => (r.Model, r.Case.Feature))
        .Select(g =>
        {
            var ok = g.Where(r => r.Error is null).ToList();
            var scores = ok.SelectMany(r => r.Scores)
                .GroupBy(s => s.Key)
                .ToDictionary(s => s.Key, s => Math.Round(s.Average(x => x.Value.Value), 2));
            var gpu = ok.Select(r => r.GpuShare).OfType<double>().ToList();
            return new ModelSummary(g.Key.Model, g.Key.Feature, ok.Count, g.Count() - ok.Count,
                Median(ok.Select(r => r.Seconds)), Median(ok.Select(r => r.TokensPerSecond)),
                gpu.Count > 0 ? gpu.Min() : null, scores);
        })
        .OrderBy(s => s.Feature, StringComparer.Ordinal)
        .ThenBy(s => s.MedianSeconds)
        .ToList();

    /// <summary>The summary as a Markdown table: one row per feature and model, fastest first within a feature.</summary>
    public static string Markdown(IReadOnlyList<ModelSummary> summary)
    {
        var evaluators = summary.SelectMany(s => s.MeanScores.Keys).Distinct().Order().ToList();
        var sb = new StringBuilder();
        sb.Append("| Feature | Model | Answers | Failed | Median s | Tokens/s | GPU |");
        foreach (var e in evaluators) sb.Append($" {e} |");
        sb.AppendLine();
        sb.Append("| --- | --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var _ in evaluators) sb.Append(" ---: |");
        sb.AppendLine();

        foreach (var s in summary)
        {
            sb.Append($"| {s.Feature} | {s.Model} | {s.Answers} | {s.Failures} | {N(s.MedianSeconds)} | {N(s.MedianTokensPerSecond)} | ");
            sb.Append(s.MinGpuShare is { } g ? $"{g:P0}".Replace(" ", "") : "?");
            sb.Append(" |");
            foreach (var e in evaluators)
                sb.Append(s.MeanScores.TryGetValue(e, out var v) ? $" {N(v)} |" : " |");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>Every run as CSV, for Excel or a chart. Scores get a column each.</summary>
    public static string Csv(IReadOnlyList<BenchRun> runs)
    {
        var evaluators = runs.SelectMany(r => r.Scores.Keys).Distinct().Order().ToList();
        var sb = new StringBuilder("case,feature,model,think,seconds,load_seconds,tokens_per_second,answer_tokens,prompt_tokens,gpu_share,error");
        foreach (var e in evaluators) sb.Append(',').Append(e);
        sb.AppendLine();
        foreach (var r in runs)
        {
            sb.Append(string.Join(',', Cell(r.Case.Id), Cell(r.Case.Feature), Cell(r.Model), r.Think ? "true" : "false",
                N(r.Seconds), N(r.LoadSeconds), N(r.TokensPerSecond), r.AnswerTokens, r.PromptTokens,
                r.GpuShare is { } g ? N(g) : "", Cell(r.Error ?? "")));
            foreach (var e in evaluators)
                sb.Append(',').Append(r.Scores.TryGetValue(e, out var s) ? N(s.Value) : "");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>Each case with every model's answer under it, plus the answer from the real game, to read side by side.</summary>
    public static string Answers(IReadOnlyList<BenchRun> runs)
    {
        var sb = new StringBuilder("# Answers\n");
        foreach (var group in runs.GroupBy(r => r.Case.Id))
        {
            var c = group.First().Case;
            sb.AppendLine().AppendLine($"## {c.Id} ({c.Feature})").AppendLine();
            if (c.RecordedAnswer.Length > 0)
                sb.AppendLine($"**In the game ({c.RecordedModel}, {N(c.RecordedSeconds)} s):** {c.RecordedAnswer}").AppendLine();
            foreach (var r in group)
            {
                var scores = string.Join(", ", r.Scores.Select(s => $"{s.Key} {N(s.Value.Value)}"));
                sb.AppendLine(r.Error is null
                    ? $"**{r.Model}** ({N(r.Seconds)} s{(scores.Length > 0 ? ", " + scores : "")}): {r.Answer}"
                    : $"**{r.Model}**: failed, {r.Error}").AppendLine();
            }
        }
        return sb.ToString();
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return 0;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    // Invariant culture: a Romanian Windows would otherwise write 1,5 and break the CSV columns.
    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Cell(string text) =>
        text.IndexOfAny([',', '"', '\n', '\r']) < 0 ? text : "\"" + text.Replace("\"", "\"\"") + "\"";
}
