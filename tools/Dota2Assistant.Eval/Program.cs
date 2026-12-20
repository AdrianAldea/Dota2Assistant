// Model test bench. Replays coach questions recorded during your games on one or more local Ollama models,
// times them, scores the answers, and writes a report you can compare.
//
//   dotnet run --project tools/Dota2Assistant.Eval -- --models gemma4:12b,qwen3:8b
//
// Options (all but --models are optional):
//   --models  a,b,c        Ollama models to compare, comma-separated. They must be downloaded (ollama pull <model>).
//   --cases   <folder>     Recorded questions. Default: %LOCALAPPDATA%\Dota2Assistant\eval-cases
//   --feature <key>        Only one feature, e.g. live_tips, game_plan, reviews, ask, why, smart_items, hero_pool.
//   --limit   <n>          At most n cases per feature (the newest), to keep a run short.
//   --think   on|off       Force thinking on or off. Default: on for game_plan, reviews and hero_pool only.
//   --repeat  <n>          Ask each case n times per model, for steadier timings. Default 1.
//   --out     <folder>     Where the report goes. Default: %LOCALAPPDATA%\Dota2Assistant\eval-results\<time>
//   --ollama  <url>        Ollama server. Default http://localhost:11434/
//
// Tip: start a bot match first, so the models share the graphics card with Dota like in a real game.

using System.Globalization;
using Dota2Assistant.Core.Eval;

var options = ParseArgs(args);
if (options is null || !options.TryGetValue("models", out var modelList))
{
    Console.WriteLine("Usage: dotnet run --project tools/Dota2Assistant.Eval -- --models gemma4:12b,qwen3:8b [--feature live_tips] [--limit 10]");
    Console.WriteLine("See the comment at the top of tools/Dota2Assistant.Eval/Program.cs for every option.");
    return 1;
}

var models = modelList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var casesFolder = options.GetValueOrDefault("cases") ?? EvalCaseFiles.DefaultFolder();
var cases = EvalCaseFiles.Load(casesFolder, (path, why) => Console.WriteLine($"Skipped {Path.GetFileName(path)}: {why}"));

if (options.TryGetValue("feature", out var feature))
    cases = cases.Where(c => c.Feature == feature).ToList();
if (options.TryGetValue("limit", out var limitText) && int.TryParse(limitText, out var limit))
    cases = cases.GroupBy(c => c.Feature).SelectMany(g => g.TakeLast(limit)).ToList();

if (cases.Count == 0)
{
    Console.WriteLine($"No recorded questions in {casesFolder}.");
    Console.WriteLine("Turn on \"Record coach questions\" in the Settings tab, play a match, then run this again.");
    return 1;
}

var plan = new BenchPlan
{
    Models = models,
    Think = options.GetValueOrDefault("think") switch { "on" => true, "off" => false, _ => null },
    Repeat = int.TryParse(options.GetValueOrDefault("repeat"), out var repeat) && repeat > 0 ? repeat : 1,
};

var outFolder = options.GetValueOrDefault("out") ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant", "eval-results",
    DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

// Long timeout: a 27B model with thinking on can take minutes for a match review.
using var http = new HttpClient
{
    BaseAddress = new Uri(options.GetValueOrDefault("ollama") ?? "http://localhost:11434/"),
    Timeout = TimeSpan.FromMinutes(10),
};

// The scorers. Add yours here (see IEvaluator in src/Dota2Assistant.Core/Eval/Evaluators.cs).
IEvaluator[] evaluators = [new LengthEvaluator()];

var runner = new EvalRunner(new OllamaBench(http), evaluators);
var total = cases.Count * models.Length * plan.Repeat;
var done = 0;
runner.Answered += run =>
{
    done++;
    var result = run.Error ?? $"{run.Seconds:0.0} s, {run.TokensPerSecond:0} tok/s{(run.GpuShare is < 1 ? $", only {run.GpuShare:P0} on GPU" : "")}";
    Console.WriteLine($"[{done}/{total}] {run.Model} · {run.Case.Feature} · {run.Case.Id}: {result}");
};

Console.WriteLine($"{cases.Count} questions × {models.Length} models from {casesFolder}");
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };

List<BenchRun> runs;
try
{
    runs = await runner.RunAsync(cases, plan, cancel.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("Stopped.");
    return 1;
}

var summary = EvalReport.Markdown(EvalReport.Summarize(runs));
Directory.CreateDirectory(outFolder);
File.WriteAllText(Path.Combine(outFolder, "summary.md"), summary);
File.WriteAllText(Path.Combine(outFolder, "runs.csv"), EvalReport.Csv(runs));
File.WriteAllText(Path.Combine(outFolder, "answers.md"), EvalReport.Answers(runs));

Console.WriteLine();
Console.WriteLine(summary);
Console.WriteLine($"Report: {outFolder} (summary.md, runs.csv, answers.md)");
return 0;

// "--name value" pairs into a dictionary. Null when an option has no value.
static Dictionary<string, string>? ParseArgs(string[] args)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--", StringComparison.Ordinal)) return null;
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return null;
        result[args[i][2..]] = args[++i];
    }
    return result;
}
