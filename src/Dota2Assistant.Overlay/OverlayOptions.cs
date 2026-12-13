using System.Globalization;

namespace Dota2Assistant.Overlay;

public sealed record OverlayOptions
{
    public string BaseUrl { get; init; } = "http://localhost:5050";
    public int Width { get; init; } = 340;
    public int Height { get; init; } = 420;

    /// <summary>Left edge in pixels. Null = top-right corner of the main screen.</summary>
    public int? X { get; init; }

    public int Y { get; init; } = 120;

    /// <summary>0.2 (very see-through) to 1 (solid).</summary>
    public double Opacity { get; init; } = 0.9;

    /// <summary>Clicks go through the overlay to the game. You can't click the overlay itself then.</summary>
    public bool ClickThrough { get; init; }

    public static OverlayOptions Parse(string[] args)
    {
        var o = new OverlayOptions();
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
                "--opacity" => o with { Opacity = Math.Clamp(double.Parse(Next(), CultureInfo.InvariantCulture), 0.2, 1.0) },
                "--click-through" => o with { ClickThrough = true },
                _ => throw new ArgumentException($"Unknown option {args[i]}"),
            };
        }
        return o;
    }
}
