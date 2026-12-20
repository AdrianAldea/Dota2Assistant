using System.Text.Json;

namespace Dota2Assistant.Core.Features;

/// <summary>The keys of the features that can be turned on and off, as used in /features and features.json.</summary>
public static class Feature
{
    public const string Picks = "picks";
    public const string Items = "items";
    public const string HeroPool = "hero_pool";
    public const string CoachExplain = "coach_explain";
    public const string Why = "why";
    public const string GamePlan = "game_plan";
    public const string LiveTips = "live_tips";
    public const string SmartItems = "smart_items";
    public const string Ask = "ask";
    public const string Reviews = "reviews";
    public const string ScreenHeroes = "screen_heroes";
    public const string ScreenItems = "screen_items";
    public const string Knowledge = "knowledge";
    public const string RecordPrompts = "record_prompts";
}

/// <summary>One feature as shown on the Settings tab.</summary>
public sealed record FeatureInfo(string Key, string Name, string Description);

/// <summary>
/// On/off switch for each feature, so every feature can be tested on its own. Changed from the Settings tab on the
/// draft page (or the overlay's tray menu for the two screen readers) and saved to
/// %LOCALAPPDATA%\Dota2Assistant\features.json, so the choice survives a restart. A feature that is off does nothing:
/// its endpoints answer 403, its background loop idles and the pages hide its buttons.
/// </summary>
public sealed class FeatureSwitches
{
    /// <summary>Every feature, in the order the Settings tab lists them.</summary>
    public static readonly IReadOnlyList<FeatureInfo> All =
    [
        new(Feature.Picks, "Pick suggestions", "Ranks heroes to pick against the enemy draft (Picks tab, overlay during hero selection)."),
        new(Feature.Items, "Item suggestions", "What to buy next, from the rules (Items tab, overlay during the match)."),
        new(Feature.HeroPool, "Hero pool", "Your most played heroes from OpenDota: Profile tab, and a bonus for them in the pick list."),
        new(Feature.CoachExplain, "Ask the coach buttons", "The coach explains the picks, the items, or your hero pool when you click."),
        new(Feature.Why, "\"Why?\" links", "The coach explains one pick or item suggestion."),
        new(Feature.GamePlan, "Game plan", "The coach's plan for your hero against this draft (Game plan tab, overlay in strategy time)."),
        new(Feature.LiveTips, "Live tips", "Short coach tips at key moments during the match."),
        new(Feature.SmartItems, "Coach's top 3 items", "The coach re-ranks the item suggestions for your exact game."),
        new(Feature.Ask, "In-game questions", "Ask the coach anything about the live game (Items tab, overlay Ctrl+Alt+A)."),
        new(Feature.Reviews, "Match reviews", "The coach reviews each match after it ends, or one you choose (Reviews tab)."),
        new(Feature.ScreenHeroes, "Recognize heroes on screen", "The overlay reads the heroes from the top bar of the Dota screen and fills in the draft."),
        new(Feature.ScreenItems, "Read enemy items on screen", "The overlay reads an enemy's items when you click on that hero."),
        new(Feature.Knowledge, "Pub stats search (RAG)", "The coach looks up STRATZ matchup and lane stats for your rank before the game plan, \"Why?\" and in-game questions. Needs a STRATZ token."),
        new(Feature.RecordPrompts, "Record coach questions", "Saves every coach question and answer as a test case for the model test bench (off by default)."),
    ];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string? _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, bool> _on;

    /// <param name="path">Where the choices are saved. Null = not saved (tests).</param>
    /// <param name="defaults">Start values for features not in the file yet (from appsettings.json). Missing = on.</param>
    public FeatureSwitches(string? path = null, IReadOnlyDictionary<string, bool>? defaults = null)
    {
        _path = path;
        _on = All.ToDictionary(f => f.Key, f => defaults?.GetValueOrDefault(f.Key, true) ?? true);
        foreach (var (key, on) in Load(path))
            if (_on.ContainsKey(key)) _on[key] = on;
    }

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant", "features.json");

    public static bool IsKnown(string key) => All.Any(f => f.Key == key);

    /// <summary>True when the feature is on. Unknown keys count as on, so a typo never silently turns something off.</summary>
    public bool IsOn(string key)
    {
        lock (_lock) return _on.GetValueOrDefault(key, true);
    }

    /// <summary>Every feature and whether it's on.</summary>
    public IReadOnlyDictionary<string, bool> Snapshot()
    {
        lock (_lock) return new Dictionary<string, bool>(_on);
    }

    /// <summary>Turns a feature on or off and saves the choice. Returns false for an unknown key.</summary>
    public bool Set(string key, bool on)
    {
        // Saved inside the lock, so two quick clicks can't leave the older choice in the file.
        lock (_lock)
        {
            if (!_on.ContainsKey(key)) return false;
            _on[key] = on;
            Save(JsonSerializer.Serialize(_on, Json));
            return true;
        }
    }

    public static string NameOf(string key) => All.FirstOrDefault(f => f.Key == key)?.Name ?? key;

    private static Dictionary<string, bool> Load(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken file just means the defaults.
        }
        return [];
    }

    private void Save(string json)
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The switch still works until the assistant restarts.
        }
    }
}
