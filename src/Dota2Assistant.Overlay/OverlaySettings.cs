using System.Globalization;
using System.Text.Json;

namespace Dota2Assistant.Overlay;

/// <summary>
/// Overlay settings. Saved to %LOCALAPPDATA%\Dota2Assistant\overlay.json when you move the window or change
/// something from the tray menu, so the overlay opens the same way next time. Command-line options win over the file.
/// </summary>
public sealed record OverlaySettings
{
    public string BaseUrl { get; init; } = "http://localhost:5050";
    public int Width { get; init; } = 340;
    public int Height { get; init; } = 420;

    /// <summary>Left edge in pixels. Null = top-right corner of the main screen.</summary>
    public int? X { get; init; }

    public int Y { get; init; } = 120;

    /// <summary>0.2 (very see-through) to 1 (solid).</summary>
    public double Opacity { get; init; } = 0.9;

    /// <summary>Clicks go through the overlay to the game. Toggle it with the hotkey or the tray menu.</summary>
    public bool ClickThrough { get; init; }

    /// <summary>Recognize the heroes from the bar at the top of the Dota screen.</summary>
    public bool ReadHeroesFromScreen { get; init; } = true;

    /// <summary>Keep a few screenshots of hero selection in the settings folder, to teach the reader that layout.</summary>
    public bool SavePickScreens { get; init; }

    /// <summary>Read enemy items from the bottom of the Dota screen when you select an enemy hero.</summary>
    public bool ReadItemsFromScreen { get; init; } = true;

    /// <summary>Keep a few pictures of the bottom HUD in the settings folder (item-screens), to check and tune the item reader.</summary>
    public bool SaveItemScreens { get; init; }

    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant");

    static readonly string FilePath = Path.Combine(Folder, "overlay.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static OverlaySettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Normalize(JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(FilePath)) ?? new());
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken settings file just means defaults.
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth interrupting the game for.
        }
    }

    /// <summary>Applies command-line options on top of these settings.</summary>
    public OverlaySettings WithArgs(string[] args)
    {
        var o = this;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value after {args[i]}");
            int Int() => int.Parse(Next(), CultureInfo.InvariantCulture);

            o = args[i].ToLowerInvariant() switch
            {
                "--url" => o with { BaseUrl = Next() },
                "--width" => o with { Width = Int() },
                "--height" => o with { Height = Int() },
                "--x" => o with { X = Int() },
                "--y" => o with { Y = Int() },
                "--opacity" => o with { Opacity = double.Parse(Next(), CultureInfo.InvariantCulture) },
                "--click-through" => o with { ClickThrough = true },
                "--no-click-through" => o with { ClickThrough = false },
                "--reset" => new OverlaySettings(),
                _ => throw new ArgumentException($"Unknown option {args[i]}"),
            };
        }
        return Normalize(o);
    }

    static OverlaySettings Normalize(OverlaySettings o) => o with
    {
        Opacity = Math.Clamp(o.Opacity, 0.2, 1.0),
        Width = Math.Clamp(o.Width, 200, 2000),
        Height = Math.Clamp(o.Height, 120, 2000),
        BaseUrl = string.IsNullOrWhiteSpace(o.BaseUrl) ? "http://localhost:5050" : o.BaseUrl.TrimEnd('/'),
    };
}
