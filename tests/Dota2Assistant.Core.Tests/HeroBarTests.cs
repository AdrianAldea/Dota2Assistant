using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;

namespace Dota2Assistant.Core.Tests;

public class HeroBarTests
{
    // Made-up portraits (smooth random patterns), so no Valve pictures are needed in the repository.
    static PixelImage Portrait(int seed)
    {
        const int W = 256, H = 144, Cell = 32;
        var random = new Random(seed);
        var corners = new double[H / Cell + 2, W / Cell + 2];
        for (var y = 0; y < corners.GetLength(0); y++)
            for (var x = 0; x < corners.GetLength(1); x++)
                corners[y, x] = random.Next(20, 236);

        var pixels = new byte[W * H * 4];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                int cx = x / Cell, cy = y / Cell;
                double fx = x % Cell / (double)Cell, fy = y % Cell / (double)Cell;
                var v = (corners[cy, cx] * (1 - fx) + corners[cy, cx + 1] * fx) * (1 - fy)
                      + (corners[cy + 1, cx] * (1 - fx) + corners[cy + 1, cx + 1] * fx) * fy;
                Put(pixels, W, x, y, (byte)v, (byte)v, (byte)v);
            }
        return new(W, H, pixels);
    }

    static void Put(byte[] pixels, int width, int x, int y, byte r, byte g, byte b)
    {
        var p = (y * width + x) * 4;
        (pixels[p], pixels[p + 1], pixels[p + 2], pixels[p + 3]) = (b, g, r, 255);
    }

    static readonly int[] LeftX = [-554, -471, -388, -305, -222], RightX = [137, 220, 303, 386, 469];

    /// <summary>Draws the top bar for heroes 1-5 (left) and 6-10 (right). Dead heroes are darker and have no mana bar.</summary>
    static PixelImage Bar(int width, int height, BarSide? allies, params int[] dead)
    {
        var scale = height / 1440.0;
        var stripHeight = HeroBarReader.StripHeight(height);
        var pixels = new byte[width * stripHeight * 4];
        for (var slot = 0; slot < 10; slot++)
        {
            var portrait = Portrait(slot + 1);
            var left = width / 2.0 + (slot < 5 ? LeftX[slot] : RightX[slot - 5]) * scale;
            double w = 48 * 16 / 9.0 * scale, h = 48 * scale, top = 5 * scale;
            for (var y = (int)top; y < top + h; y++)
                for (var x = (int)left + 2; x < left + w - 2; x++)
                {
                    int sx = Math.Clamp((int)((x - left) / w * 256), 0, 255), sy = Math.Clamp((int)((y - top) / h * 144), 0, 143);
                    var v = portrait.Bgra[(sy * 256 + sx) * 4];
                    if (dead.Contains(slot + 1)) v /= 3;
                    Put(pixels, width, x, y, v, v, v);
                }
            if (allies == (slot < 5 ? BarSide.Left : BarSide.Right) && !dead.Contains(slot + 1))
                for (var y = (int)(63 * scale); y < (int)(73 * scale); y++)
                    for (var x = (int)(left + 4 * scale); x < left + 78 * scale; x++)
                        Put(pixels, width, x, y, 104, 161, 246);
        }
        return new(width, stripHeight, pixels);
    }

    static HeroBarReader Reader()
    {
        var reader = new HeroBarReader();
        for (var id = 1; id <= 40; id++)
            reader.AddPortrait(id, Portrait(id));
        return reader;
    }

    [Theory]
    [InlineData(3440, 1440)]
    [InlineData(2560, 1440)]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    public void Reads_all_ten_heroes_and_my_side_at_common_resolutions(int width, int height)
    {
        var reading = Reader().Read(Bar(width, height, BarSide.Right, dead: [3, 10]), height);

        Assert.Equal([1, 2, 3, 4, 5], reading.Left);
        Assert.Equal([6, 7, 8, 9, 10], reading.Right);
        Assert.Equal(BarSide.Right, reading.MySide);
    }

    [Fact]
    public void Kill_streak_glow_does_not_hide_a_hero()
    {
        var bar = Bar(1920, 1080, BarSide.Right);
        // Brighten the first portrait more and more toward its bottom edge, like Dota's blue glow.
        for (var y = 4; y < 40; y++)
            for (var x = 544; x < 608; x++)
                for (var c = 0; c < 3; c++)
                {
                    var p = (y * bar.Width + x) * 4 + c;
                    bar.Bgra[p] = (byte)Math.Min(255, bar.Bgra[p] * 0.6 + y * 2.5);
                }

        Assert.Equal([1, 2, 3, 4, 5], Reader().Read(bar, 1080).Left);
    }

    [Fact]
    public void Side_is_unknown_without_ally_marks() =>
        Assert.Null(Reader().Read(Bar(1920, 1080, allies: null), 1080).MySide);

    /// <summary>Draws the hero selection header, with the given hero in each of the ten slots (0 = not picked yet).</summary>
    static PixelImage PickBar(int width, int height, params int[] slots)
    {
        var scale = height / 1440.0;
        var pixels = new byte[width * HeroBarReader.StripHeight(height) * 4];
        for (var slot = 0; slot < slots.Length; slot++)
        {
            if (slots[slot] == 0) continue;
            var portrait = Portrait(slots[slot]);
            double left = width / 2.0 + (slot < 5 ? -1001.5 + 165 * slot : 181 + 165 * (slot - 5)) * scale;
            double w = 88 * 16 / 9.0 * scale, h = 88 * scale, top = 8 * scale;
            for (var y = (int)top; y < top + h; y++)
                for (var x = Math.Max(0, (int)left); x < left + w; x++)
                {
                    var v = portrait.Bgra[(Math.Clamp((int)((y - top) / h * 144), 0, 143) * 256 + Math.Clamp((int)((x - left) / w * 256), 0, 255)) * 4];
                    Put(pixels, width, x, y, v, v, v);
                }
        }
        return new(width, HeroBarReader.StripHeight(height), pixels);
    }

    [Theory]
    [InlineData(3440, 1440)]
    [InlineData(1920, 1080)]
    public void Reads_heroes_one_by_one_during_hero_selection(int width, int height)
    {
        var first = Reader().Read(PickBar(width, height, 0, 0, 0, 0, 0, 0, 8, 0, 0, 0), height);
        Assert.Equal(BarLayout.Pick, first.Layout);
        Assert.Empty(first.Left);
        Assert.Equal([8], first.Right);

        var all = Reader().Read(PickBar(width, height, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10), height);
        Assert.Equal([1, 2, 3, 4, 5], all.Left);
        Assert.Equal([6, 7, 8, 9, 10], all.Right);
    }

    [Fact]
    public void Finds_nothing_when_the_bar_is_not_there()
    {
        var height = HeroBarReader.StripHeight(1080);
        var noise = new byte[1920 * height * 4];
        new Random(7).NextBytes(noise);

        Assert.Equal(HeroBarReading.Empty, Reader().Read(new(1920, height, new byte[noise.Length]), 1080));
        Assert.Equal(HeroBarReading.Empty, Reader().Read(new(1920, height, noise), 1080));
    }

    // ---- saving the reading as the draft ----

    static readonly HeroBarReading Full = new([1, 2, 3, 4, 5], [6, 7, 8, 9, 10], BarSide.Right);

    [Fact]
    public void Other_side_becomes_the_enemies_and_my_hero_is_left_out()
    {
        var draft = new ScreenDraft().Apply(Full, new() { Banned = ["20"] }, myTeam: null, myHeroId: 9, DateTimeOffset.UtcNow);

        Assert.NotNull(draft);
        Assert.Equal(["1", "2", "3", "4", "5"], draft.Enemies);
        Assert.Equal(["6", "7", "8", "10"], draft.Allies);
        Assert.Equal(["20"], draft.Banned);
        Assert.Equal("detected", draft.Source);
    }

    [Fact]
    public void Team_from_the_game_wins_over_the_screen() =>
        Assert.Equal(["6", "7", "8", "9", "10"], new ScreenDraft().Apply(Full, new(), myTeam: 2, myHeroId: null, DateTimeOffset.UtcNow)!.Enemies);

    [Fact]
    public void Nothing_is_saved_when_the_side_is_unknown() =>
        Assert.Null(new ScreenDraft().Apply(Full with { MySide = null }, new(), null, null, DateTimeOffset.UtcNow));

    [Fact]
    public void Enemies_are_added_as_they_are_picked()
    {
        var screen = new ScreenDraft();
        var draft = screen.Apply(new([1], [6], null, BarLayout.Pick), new() { Enemies = ["30"] }, myTeam: 2, myHeroId: 1, DateTimeOffset.UtcNow)!;
        Assert.Equal(["6", "30"], draft.Enemies); // 30 was entered by hand

        draft = screen.Apply(new([1, 2], [6, 7], null, BarLayout.Pick), draft, 2, 1, DateTimeOffset.UtcNow)!;
        Assert.Equal(["6", "7", "30"], draft.Enemies);
        Assert.Equal(["2"], draft.Allies);

        Assert.Equal(["6", "7", "8", "9", "10"], screen.Apply(Full, draft, 2, 1, DateTimeOffset.UtcNow)!.Enemies);
    }

    [Fact]
    public void Same_heroes_are_filled_in_again_in_the_next_match()
    {
        var screen = new ScreenDraft();
        Assert.NotNull(screen.Apply(Full, new(), null, null, DateTimeOffset.UtcNow));
        Assert.Null(screen.Apply(Full, new(), null, null, DateTimeOffset.UtcNow));

        screen.Reset();
        Assert.NotNull(screen.Apply(Full, new(), null, null, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Side_is_remembered_during_the_match()
    {
        var screen = new ScreenDraft();
        screen.Apply(Full with { Left = [1, 2] }, new(), null, null, DateTimeOffset.UtcNow);

        Assert.Equal(["1", "2", "3", "4", "5"], screen.Apply(Full with { MySide = null }, new(), null, null, DateTimeOffset.UtcNow)!.Enemies);
        Assert.Null(screen.Apply(new([21, 22, 23], [24, 25, 26], null), new(), null, null, DateTimeOffset.UtcNow)); // next match
    }

    [Fact]
    public void A_manual_change_stays_until_a_new_hero_is_seen()
    {
        var screen = new ScreenDraft();
        Assert.NotNull(screen.Apply(Full, new(), null, null, DateTimeOffset.UtcNow));

        Assert.Null(screen.Apply(Full, new() { Enemies = ["30"] }, null, null, DateTimeOffset.UtcNow));
        Assert.NotNull(screen.Apply(Full with { Left = [11, 12, 13, 14, 15] }, new(), null, null, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void An_unreadable_enemy_keeps_the_one_entered_by_hand()
    {
        var draft = new ScreenDraft().Apply(Full with { Left = [1, 2, 3, 4] }, new() { Enemies = ["1", "33"] }, null, null, DateTimeOffset.UtcNow);

        Assert.Equal(["1", "2", "3", "4", "33"], draft!.Enemies);
    }
}