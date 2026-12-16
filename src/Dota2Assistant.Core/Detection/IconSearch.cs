namespace Dota2Assistant.Core.Detection;

/// <summary>One icon found on screen. X, Y, Width and Height are in pixels of the searched picture.</summary>
public sealed record IconHit(int Template, double X, double Y, double Width, double Height, float Score)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    /// <summary>True when the two boxes cover much of each other (the same icon found twice).</summary>
    public bool Overlaps(IconHit other)
    {
        var w = Math.Min(Right, other.Right) - Math.Max(X, other.X);
        var h = Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y);
        return w > 0 && h > 0 && w * h > 0.3 * Math.Min(Width * Height, other.Width * other.Height);
    }
}

/// <summary>
/// Finds small pictures (ability and item icons) anywhere in a part of the screen, at a few sizes, without knowing the
/// exact HUD layout. Each icon is reduced to a brightness pattern on a small grid (minus its average, scaled to length 1),
/// so a darker icon (on cooldown, or not enough mana) still matches. A rough 6×5 grid screens every position;
/// only positions that pass are compared again on a finer 12×9 grid.
/// </summary>
public sealed class IconSearch
{
    const int CoarseW = 6, CoarseH = 5, FineW = 12, FineH = 9;
    // The HUD draws a frame around each icon: compare only the inside.
    const double Inset = 0.1;

    readonly List<(float[] Coarse, float[] Fine)> _templates = [];

    public int Count => _templates.Count;

    /// <summary>
    /// Adds a template and returns its index, or -1 when the picture is flat (one colour, no detail): such an icon
    /// can't be told apart from anything, and adding it would break every later search.
    /// </summary>
    public int Add(PixelImage icon)
    {
        var sums = new Integral(icon);
        if (sums.Pattern(0, 0, icon.Width, icon.Height, CoarseW, CoarseH) is not { } coarse
            || sums.Pattern(0, 0, icon.Width, icon.Height, FineW, FineH) is not { } fine)
            return -1;
        _templates.Add((coarse, fine));
        return _templates.Count - 1;
    }

    /// <param name="picture">Where to look.</param>
    /// <param name="area">The part of the picture to search (x, y, width, height).</param>
    /// <param name="sizes">Icon sizes in pixels to try (width, height).</param>
    /// <param name="only">Templates to compare, or null for all.</param>
    /// <param name="minScore">1 = identical. Right icons score about 0.85 or more.</param>
    /// <param name="minLead">How much the best template must beat the second best at the same spot.</param>
    /// <returns>The best non-overlapping hits, best first.</returns>
    public List<IconHit> Find(PixelImage picture, (double X, double Y, double W, double H) area,
        IEnumerable<(double W, double H)> sizes, IReadOnlyCollection<int>? only = null,
        float minScore = 0.8f, float minLead = 0.08f)
    {
        var sums = new Integral(picture);
        return Find(sums, area, sizes, only, minScore, minLead);
    }

    /// <summary>Same as the other overload, for several searches in one picture (the sums are made once).</summary>
    public List<IconHit> Find(Integral sums, (double X, double Y, double W, double H) area,
        IEnumerable<(double W, double H)> sizes, IReadOnlyCollection<int>? only = null,
        float minScore = 0.8f, float minLead = 0.08f)
    {
        var templates = (only ?? Enumerable.Range(0, _templates.Count).ToList()).ToArray();
        var hits = new List<IconHit>();
        // A wrong icon rarely passes the rough grid with more than this below the final bar.
        var coarseMin = minScore - 0.15f;

        foreach (var (w, h) in sizes)
        {
            // Steps of 1/12 of the icon: the finer grid still lines up well enough.
            var step = Math.Max(1.0, Math.Min(w, h) / 12);
            for (var y = Math.Max(0, area.Y); y + h <= Math.Min(sums.Height, area.Y + area.H); y += step)
                for (var x = Math.Max(0, area.X); x + w <= Math.Min(sums.Width, area.X + area.W); x += step)
                {
                    var coarse = sums.Pattern(x, y, w, h, CoarseW, CoarseH);
                    if (coarse is null) continue; // flat area: no icon here

                    float[]? fine = null;
                    int best = -1;
                    float bestScore = 0, second = 0;
                    foreach (var t in templates)
                    {
                        if (Dot(coarse, _templates[t].Coarse) < coarseMin) continue;
                        fine ??= sums.Pattern(x, y, w, h, FineW, FineH)!;
                        var score = Dot(fine, _templates[t].Fine);
                        if (score > bestScore) { second = bestScore; bestScore = score; best = t; }
                        else if (score > second) second = score;
                    }
                    if (best >= 0 && bestScore >= minScore && bestScore - second >= minLead)
                        hits.Add(new IconHit(best, x, y, w, h, bestScore));
                }
        }

        // Keep the best hit where several overlap (neighbouring positions and sizes find the same icon).
        var kept = new List<IconHit>();
        foreach (var hit in hits.OrderByDescending(h => h.Score))
            if (!kept.Any(k => k.Overlaps(hit)))
                kept.Add(hit);
        return kept;
    }

    static float Dot(float[] a, float[] b)
    {
        float sum = 0;
        for (var i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }

    /// <summary>
    /// Running sums of brightness (an "integral image"), so the average of any box costs four lookups.
    /// That keeps the search fast enough to run every few seconds.
    /// </summary>
    public sealed class Integral
    {
        readonly double[] _sum;
        public int Width { get; }
        public int Height { get; }

        public Integral(PixelImage image)
        {
            Width = image.Width;
            Height = image.Height;
            _sum = new double[(Width + 1) * (Height + 1)];
            for (var y = 0; y < Height; y++)
            {
                double row = 0;
                for (var x = 0; x < Width; x++)
                {
                    var p = (y * Width + x) * 4;
                    row += 0.114 * image.Bgra[p] + 0.587 * image.Bgra[p + 1] + 0.299 * image.Bgra[p + 2];
                    _sum[(y + 1) * (Width + 1) + x + 1] = _sum[y * (Width + 1) + x + 1] + row;
                }
            }
        }

        /// <summary>Average brightness of a box; parts outside the picture are left out.</summary>
        double Average(double x0, double y0, double x1, double y1)
        {
            int left = Math.Clamp((int)Math.Round(x0), 0, Width - 1), right = Math.Clamp((int)Math.Round(x1), left + 1, Width);
            int top = Math.Clamp((int)Math.Round(y0), 0, Height - 1), bottom = Math.Clamp((int)Math.Round(y1), top + 1, Height);
            var s = _sum[bottom * (Width + 1) + right] - _sum[top * (Width + 1) + right]
                  - _sum[bottom * (Width + 1) + left] + _sum[top * (Width + 1) + left];
            return s / ((right - left) * (bottom - top));
        }

        /// <summary>The brightness pattern of a box on a gw × gh grid, or null when the box is flat (no detail).</summary>
        public float[]? Pattern(double x, double y, double w, double h, int gw, int gh)
        {
            x += w * Inset; y += h * Inset; w *= 1 - 2 * Inset; h *= 1 - 2 * Inset;
            var v = new float[gw * gh];
            double mean = 0;
            for (var cy = 0; cy < gh; cy++)
                for (var cx = 0; cx < gw; cx++)
                {
                    var a = Average(x + cx * w / gw, y + cy * h / gh, x + (cx + 1) * w / gw, y + (cy + 1) * h / gh);
                    v[cy * gw + cx] = (float)a;
                    mean += a;
                }
            mean /= v.Length;
            double length = 0;
            for (var i = 0; i < v.Length; i++)
                length += (v[i] - mean) * (v[i] - mean);
            length = Math.Sqrt(length);
            if (length < 2) return null;
            for (var i = 0; i < v.Length; i++)
                v[i] = (float)((v[i] - mean) / length);
            return v;
        }
    }
}
