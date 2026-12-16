using System.Drawing.Imaging;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dota2Assistant.Core.Detection;

namespace Dota2Assistant.Overlay;

/// <summary>
/// Every few seconds, while Dota 2 is the active window, takes a picture of the hero bar at the top of the screen,
/// recognizes the heroes and sends their ids to the assistant. Pictures stay in memory. It only looks at the
/// screen, like a screenshot tool: it doesn't touch the game or its memory.
/// </summary>
internal sealed class HeroScreenWatcher : IDisposable
{
    const string PortraitUrl = "https://cdn.cloudflare.steamstatic.com/apps/dota2/images/dota_react/heroes/";
    const int MaxPickScreens = 12;

    static readonly string PortraitFolder = Path.Combine(OverlaySettings.Folder, "portraits");
    static readonly string PickScreenFolder = Path.Combine(OverlaySettings.Folder, "pick-screens");
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter() },
    };

    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 4000 };
    readonly string baseUrl;
    readonly bool savePickScreens;
    HeroBarReader? reader;
    DateTime lastPickScreen;
    bool busy;

    public HeroScreenWatcher(OverlaySettings settings)
    {
        baseUrl = settings.BaseUrl;
        savePickScreens = settings.SavePickScreens;
        timer.Tick += async (_, _) => await TickAsync();
    }

    public bool Enabled { get => timer.Enabled; set => timer.Enabled = value; }

    async Task TickAsync()
    {
        if (busy || !Win32.TryGetActiveWindowOf("dota2", out var window)) return;
        busy = true;
        try
        {
            reader ??= await LoadPortraitsAsync();
            if (reader is null) return;

            var reading = await Task.Run(() =>
            {
                using var strip = Capture(window with { Height = HeroBarReader.StripHeight(window.Height) });
                return reader.Read(ToPixels(strip), window.Height);
            });
            using var response = await http.PostAsJsonAsync(baseUrl + "/detect/screen", reading, Json);
            if (savePickScreens && response.IsSuccessStatusCode)
                SavePickScreen(await response.Content.ReadFromJsonAsync<ScreenReply>(Json), window);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException
            or System.Runtime.InteropServices.ExternalException)
        {
            // The assistant isn't running, no internet, or the screen couldn't be read. Try again on the next tick.
        }
        finally { busy = false; }
    }

    /// <summary>Downloads the portraits once and keeps them on disk. Null until the assistant has its hero data.</summary>
    async Task<HeroBarReader?> LoadPortraitsAsync()
    {
        var heroes = await http.GetFromJsonAsync<List<HeroInfo>>(baseUrl + "/heroes", Json);
        if (heroes is not { Count: > 0 }) return null;

        Directory.CreateDirectory(PortraitFolder);
        var result = new HeroBarReader();
        foreach (var hero in heroes)
        {
            var name = hero.Name.Replace("npc_dota_hero_", "");
            if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) continue;
            var path = Path.Combine(PortraitFolder, name + ".png");
            if (!File.Exists(path))
            {
                using var response = await http.GetAsync(PortraitUrl + name + ".png");
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound) continue; // a new hero without a picture yet
                var bytes = await response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync();
                await File.WriteAllBytesAsync(path + ".tmp", bytes);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            try
            {
                using var picture = new Bitmap(path);
                result.AddPortrait(hero.Id, ToPixels(picture));
            }
            catch (ArgumentException) { File.Delete(path); } // not a picture; download it again next time
        }
        return result;
    }

    /// <summary>
    /// Off by default ("SavePickScreens" in overlay.json). Keeps a few local screenshots of the hero selection screen,
    /// to teach the reader that layout later.
    /// </summary>
    void SavePickScreen(ScreenReply? reply, Rectangle window)
    {
        if (reply?.Phase is not ("DOTA_GAMERULES_STATE_HERO_SELECTION" or "DOTA_GAMERULES_STATE_STRATEGY_TIME")
            || DateTime.UtcNow - lastPickScreen < TimeSpan.FromSeconds(10)
            || !Win32.TryGetActiveWindowOf("dota2", out _)) return;
        lastPickScreen = DateTime.UtcNow;

        Directory.CreateDirectory(PickScreenFolder);
        using (var shot = Capture(window))
            shot.Save(Path.Combine(PickScreenFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}.png"), ImageFormat.Png);
        foreach (var old in Directory.GetFiles(PickScreenFolder, "*.png").OrderDescending().Skip(MaxPickScreens))
            File.Delete(old);
    }

    internal static Bitmap Capture(Rectangle area)
    {
        var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        return bitmap;
    }

    internal static PixelImage ToPixels(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[bitmap.Width * bitmap.Height * 4]; // 32-bit rows have no padding
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return new(bitmap.Width, bitmap.Height, pixels);
        }
        finally { bitmap.UnlockBits(data); }
    }

    public void Dispose()
    {
        timer.Dispose();
        http.Dispose();
    }

    sealed record HeroInfo(int Id, string Name);
    sealed record ScreenReply(string? Phase);
}