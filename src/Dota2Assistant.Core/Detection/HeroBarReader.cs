namespace Dota2Assistant.Core.Detection;

/// <summary>A picture as 32-bit BGRA pixels, rows from top to bottom without padding.</summary>
public sealed record PixelImage(int Width, int Height, byte[] Bgra);

public enum BarSide { Left, Right }

/// <summary>Match = the bar during the game. Pick = the bigger portraits during hero selection and strategy time.</summary>
public enum BarLayout { Match, Pick }

/// <summary>
/// Heroes read from the bar at the top of the Dota screen. Radiant is always on the left.
/// MySide is the side with ally marks (ultimate diamonds or mana bars) under the portraits, or null when there are none.
/// </summary>
public sealed record HeroBarReading(IReadOnlyList<int> Left, IReadOnlyList<int> Right, BarSide? MySide, BarLayout Layout = BarLayout.Match)
{
    public static readonly HeroBarReading Empty = new([], [], null);
}

/// <summary>
/// Recognizes the hero portraits at the top of the screen, in the game and during hero selection, by comparing them with Valve's portrait pictures.
/// It compares the fine brightness pattern, not colors, so greyed-out (dead) and glowing (kill streak) heroes are found too.
/// Give it the top of the game window, at least <see cref="StripHeight"/> pixels high.
/// </summary>
public sealed class HeroBarReader
{
    // Positions measured at 1440 pixels high. The HUD scales with the window height and is centered horizontally.
    const double RefHeight = 1440;

    /// <param name="MinHeroes">Fewer portraits than this means it isn't this bar (menus, loading, another window).</param>
    sealed record Layout(BarLayout Kind, double Top, double Height, double[] Left, double[] Right, int MinHeroes)
    {
        public double Width => Height * 16 / 9;
    }

    static readonly Layout MatchBar = new(BarLayout.Match, 5, 48, [-554, -471, -388, -305, -222], [137, 220, 303, 386, 469], MinHeroes: 4);

    // Heroes appear one by one here, so a single portrait counts.
    static readonly Layout PickBar = new(BarLayout.Pick, 8, 88, [-1001.5, -836.5, -671.5, -506.5, -341.5], [181, 346, 511, 676, 841], MinHeroes: 1);

    const int GridW = 32, GridH = 18;
    // In real matches the right hero scores 0.91 or more, and the best wrong one 0.44 or less.
    const double MinScore = 0.75, MinLead = 0.2;

    readonly List<(int HeroId, float[] Pattern)> _portraits = [];

    public int PortraitCount => _portraits.Count;

    public static int StripHeight(int windowHeight) => (int)Math.Ceiling(104 * windowHeight / RefHeight);

    public void AddPortrait(int heroId, PixelImage picture) =>
        _portraits.Add((heroId, Pattern(Brightness(picture), picture.Width, picture.Height, 0, 0, picture.Width, picture.Height)));

    /// <param name="strip">The top of the game window, full width.</param>
    /// <param name="windowHeight">Height of the whole game window, which sets the HUD size.</param>
    public HeroBarReading Read(PixelImage strip, int windowHeight)
    {
        var scale = windowHeight / RefHeight;
        var gray = Brightness(strip);
        var match = Read(MatchBar, gray, strip, scale);
        return match != HeroBarReading.Empty ? match : Read(PickBar, gray, strip, scale);
    }

    HeroBarReading Read(Layout layout, float[] gray, PixelImage strip, double scale)
    {
        var left = layout.Left.Select(x => FindHero(layout, gray, strip, x, scale)).ToList();
        var right = layout.Right.Select(x => FindHero(layout, gray, strip, x, scale)).ToList();

        var found = left.Concat(right).OfType<int>().ToList();
        // A hero can only be in the match once; a repeat means we're not looking at the bar.
        if (found.Count < layout.MinHeroes || found.Distinct().Count() != found.Count)
            return HeroBarReading.Empty;

        // The pick screen doesn't mark allies; there the side comes from Dota's game data.
        if (layout.Kind == BarLayout.Pick)
            return new([.. left.OfType<int>()], [.. right.OfType<int>()], null, BarLayout.Pick);

        int leftAllies = layout.Left.Count(x => IsAlly(strip, x, scale)), rightAllies = layout.Right.Count(x => IsAlly(strip, x, scale));
        BarSide? mySide = leftAllies >= 2 && rightAllies == 0 ? BarSide.Left : rightAllies >= 2 && leftAllies == 0 ? BarSide.Right : null;
        return new([.. left.OfType<int>()], [.. right.OfType<int>()], mySide);
    }

    int? FindHero(Layout layout, float[] gray, PixelImage strip, double slotX, double scale)
    {
        var best = new float[_portraits.Count];
        // Small shifts absorb rounding at other resolutions.
        for (var h = layout.Height - 1; h <= layout.Height + 1; h++)
            for (var dy = -1.5; dy <= 1.5; dy += 0.75)
                for (var dx = -3.0; dx <= 3; dx++)
                {
                    var w = h * 16 / 9;
                    var pattern = Pattern(gray, strip.Width, strip.Height,
                        strip.Width / 2.0 + (slotX + dx + (layout.Width - w) / 2) * scale, (layout.Top + dy) * scale, w * scale, h * scale);
                    for (var i = 0; i < best.Length; i++)
                        best[i] = Math.Max(best[i], Dot(pattern, _portraits[i].Pattern));
                }

        int first = -1;
        float second = 0;
        for (var i = 0; i < best.Length; i++)
        {
            if (first < 0 || best[i] > best[first]) { second = first < 0 ? 0 : best[first]; first = i; }
            else second = Math.Max(second, best[i]);
        }
        return first >= 0 && best[first] >= MinScore && best[first] - second >= MinLead ? _portraits[first].HeroId : null;
    }

    /// <summary>
    /// Only allies have these under their portrait: a diamond once they have their ultimate (green = ready,
    /// grey = not ready), and health and mana bars, which Dota doesn't always show.
    /// </summary>
    static bool IsAlly(PixelImage strip, double slotX, double scale)
    {
        bool Is(double x, double y, int r, int g, int b, int tolerance)
        {
            int px = (int)Math.Round(strip.Width / 2.0 + (slotX + x) * scale), py = (int)Math.Round(y * scale);
            if (px < 0 || px >= strip.Width || py >= strip.Height) return false;
            var p = (py * strip.Width + px) * 4;
            return Math.Abs(strip.Bgra[p] - b) <= tolerance && Math.Abs(strip.Bgra[p + 1] - g) <= tolerance && Math.Abs(strip.Bgra[p + 2] - r) <= tolerance;
        }

        var ready = Is(35, 50, 18, 207, 66, 25) && Is(38, 50, 18, 207, 66, 25) && Is(35, 53, 28, 180, 53, 25) && Is(38, 53, 28, 180, 53, 25);
        var notReady = Is(35, 50, 34, 31, 31, 9) && Is(38, 50, 31, 29, 29, 9) && Is(35, 53, 44, 40, 41, 9) && Is(38, 53, 42, 38, 38, 9);
        // The first part of the mana bar, so it also works when the hero is low on mana.
        var manaBar = Enumerable.Range(0, 5).Count(i => Is(9 + i * 2, 67, 104, 161, 246, 22)) >= 4;
        return ready || notReady || manaBar;
    }

    // ---- pattern = average brightness per grid cell minus its surroundings (removes glow), scaled so dimming doesn't matter ----

    // Skip the slanted sides and the corners where Dota draws rank badges.
    static bool Used(int x, int y) => x is >= 6 and < 27 && y is >= 1 and < 16 && !(x >= 21 && y >= 9) && !(x < 12 && y >= 10);

    static readonly (int X, int Y)[] Cells =
        [.. from y in Enumerable.Range(0, GridH) from x in Enumerable.Range(0, GridW) where Used(x, y) select (x, y)];

    static float[] Pattern(float[] gray, int width, int height, double x, double y, double w, double h)
    {
        var grid = new float[GridW * GridH];
        for (var cy = 0; cy < GridH; cy++)
            for (var cx = 0; cx < GridW; cx++)
                grid[cy * GridW + cx] = Average(gray, width, height, x + cx * w / GridW, y + cy * h / GridH, x + (cx + 1) * w / GridW, y + (cy + 1) * h / GridH);

        var v = new float[Cells.Length];
        for (var i = 0; i < v.Length; i++)
        {
            var (cx, cy) = Cells[i];
            v[i] = grid[cy * GridW + cx] - Average(grid, GridW, GridH, cx - 3, cy - 3, cx + 4, cy + 4);
        }
        var mean = v.Average();
        var length = MathF.Sqrt(v.Sum(a => (a - mean) * (a - mean)));
        for (var i = 0; i < v.Length; i++)
            v[i] = length < 1 ? 0 : (v[i] - mean) / length;
        return v;
    }

    static float Average(float[] gray, int width, int height, double x0, double y0, double x1, double y1)
    {
        // Parts outside the picture are left out.
        int left = Math.Clamp((int)Math.Round(x0), 0, width - 1), right = Math.Clamp((int)Math.Round(x1), left + 1, width);
        int top = Math.Clamp((int)Math.Round(y0), 0, height - 1), bottom = Math.Clamp((int)Math.Round(y1), top + 1, height);
        float sum = 0;
        for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
                sum += gray[y * width + x];
        return sum / ((right - left) * (bottom - top));
    }

    static float Dot(float[] a, float[] b)
    {
        float sum = 0;
        for (var i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }

    static float[] Brightness(PixelImage image)
    {
        var gray = new float[image.Width * image.Height];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
            gray[i] = 0.114f * image.Bgra[p] + 0.587f * image.Bgra[p + 1] + 0.299f * image.Bgra[p + 2];
        return gray;
    }
}