using System.Text.Json;
using System.Text.Json.Serialization;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Core.Eval;

/// <summary>
/// One saved coach question, replayed later on other models to compare them (the model test bench).
/// Written by <see cref="RecordingCoachLlm"/> while you play; read by the Dota2Assistant.Eval console app.
/// The file is plain JSON, so you can edit it by hand, for example to add <see cref="Expect"/> rules.
/// </summary>
public sealed record EvalCase
{
    /// <summary>File name without .json, e.g. "live_tips-20261220-171405-123". Set when loaded or saved.</summary>
    public string Id { get; init; } = "";

    /// <summary>Which coach feature asked: one of the <see cref="Feature"/> keys, e.g. "live_tips".</summary>
    public string Feature { get; init; } = "";

    /// <summary>The instructions the model got (the system prompt).</summary>
    public string System { get; init; } = "";

    /// <summary>The facts and question the model got (the user prompt).</summary>
    public string Prompt { get; init; } = "";

    /// <summary>The answer length the app allowed (num_predict for Ollama, max_tokens for Claude).</summary>
    public int MaxTokens { get; init; }

    /// <summary>The model that answered in the real game, and its answer: the baseline to beat.</summary>
    public string RecordedModel { get; init; } = "";
    public string RecordedAnswer { get; init; } = "";
    public double RecordedSeconds { get; init; }
    public DateTimeOffset RecordedAt { get; init; }

    /// <summary>Optional rules an evaluator can check. Empty when recorded; you fill them in by hand.</summary>
    public EvalExpectations Expect { get; init; } = new();
}

/// <summary>
/// Hand-written checks for one case. All optional. They are only data: an evaluator decides how to use them.
/// </summary>
public sealed record EvalExpectations
{
    /// <summary>Words or names a good answer should contain, e.g. "Black King Bar".</summary>
    public List<string> MustMention { get; init; } = [];

    /// <summary>Words that mean the answer is wrong, e.g. a hero that is not in this match.</summary>
    public List<string> MustNotMention { get; init; } = [];

    /// <summary>The longest answer that is still useful, in words. Null = no limit.</summary>
    public int? MaxWords { get; init; }

    /// <summary>Free text for you or an AI judge: what a great answer would say.</summary>
    public string? Notes { get; init; }
}

/// <summary>Reads and writes <see cref="EvalCase"/> files, one case per .json file.</summary>
public static class EvalCaseFiles
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>%LOCALAPPDATA%\Dota2Assistant\eval-cases: where the app saves questions while you play.</summary>
    public static string DefaultFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant", "eval-cases");

    /// <summary>Saves a case as &lt;folder&gt;/&lt;feature&gt;-&lt;time&gt;.json and returns the path.</summary>
    public static string Save(string folder, EvalCase c)
    {
        Directory.CreateDirectory(folder);
        // Milliseconds keep two questions in the same second apart; the counter covers the rare exact tie.
        var stem = $"{c.Feature}-{c.RecordedAt.ToLocalTime():yyyyMMdd-HHmmss-fff}";
        var path = Path.Combine(folder, stem + ".json");
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(folder, $"{stem}-{n}.json");

        File.WriteAllText(path, JsonSerializer.Serialize(c with { Id = Path.GetFileNameWithoutExtension(path) }, Json));
        return path;
    }

    /// <summary>
    /// Every case in the folder (and its subfolders, so you can sort them into folders by hand), oldest first.
    /// A file that isn't a valid case is skipped and reported through <paramref name="skipped"/>.
    /// </summary>
    public static List<EvalCase> Load(string folder, Action<string, string>? skipped = null)
    {
        var cases = new List<EvalCase>();
        if (!Directory.Exists(folder)) return cases;

        foreach (var path in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order())
        {
            try
            {
                var c = JsonSerializer.Deserialize<EvalCase>(File.ReadAllText(path), Json);
                if (c is null || string.IsNullOrWhiteSpace(c.Prompt))
                {
                    skipped?.Invoke(path, "no prompt");
                    continue;
                }
                // The file name wins, so a copied and renamed file gets its own id.
                cases.Add(c with { Id = Path.GetFileNameWithoutExtension(path) });
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                skipped?.Invoke(path, ex.Message);
            }
        }
        return cases.OrderBy(c => c.RecordedAt).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The feature behind a system prompt. Every feature has its own instructions, so the system prompt alone tells
    /// them apart, and no call site has to say which feature it is.
    /// </summary>
    public static string FeatureOf(string system) => system switch
    {
        _ when system == CoachPrompts.LiveSystem => Features.Feature.LiveTips,
        _ when system == CoachPrompts.PlanSystem => Features.Feature.GamePlan,
        _ when system == CoachPrompts.ReviewSystem => Features.Feature.Reviews,
        _ when system == CoachPrompts.WhySystem => Features.Feature.Why,
        _ when system == CoachPrompts.AskSystem => Features.Feature.Ask,
        _ when system == SmartItems.System => Features.Feature.SmartItems,
        _ when system == HeroPoolPrompts.System => Features.Feature.HeroPool,
        _ when system == CoachPrompts.System => Features.Feature.CoachExplain,
        _ => "other",
    };
}
