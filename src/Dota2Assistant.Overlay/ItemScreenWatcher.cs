using System.Drawing.Imaging;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dota2Assistant.Core.Detection;

namespace Dota2Assistant.Overlay;

/// <summary>
/// Reads enemy items from the screen. Dota shows an enemy's inventory at the bottom of the screen while you have
/// that enemy selected (click the hero, or its portrait in the top bar). Every 3 seconds during a match, while
/// Dota 2 is the active window, this looks at the bottom of the screen, and when it finds an enemy's abilities there,
/// reads the items next to them and sends them to the assistant. Like the hero recognition it only looks at the
/// screen: it never touches the game or its memory.
/// </summary>
internal sealed class ItemScreenWatcher : IDisposable
{
    const string CdnUrl = "https://cdn.cloudflare.steamstatic.com/apps/dota2/images/dota_react/";
    const int MaxSavedScreens = 12;

    static readonly string AbilityFolder = Path.Combine(OverlaySettings.Folder, "abilities");
    static readonly string ItemFolder = Path.Combine(OverlaySettings.Folder, "items");
    static readonly string SavedScreenFolder = Path.Combine(OverlaySettings.Folder, "item-screens");
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 3000 };
    readonly string baseUrl;
    readonly bool saveScreens;
    EnemyItemReader? reader;
    string readerFor = "";
    DateTime lastSaved;
    // When each enemy's items were last read: reading items is the slow part, and items change only every minute or so.
    readonly Dictionary<int, DateTime> itemsReadAt = [];
    static readonly TimeSpan ReadItemsEvery = TimeSpan.FromSeconds(15);
    bool busy;

    public ItemScreenWatcher(OverlaySettings settings)
    {
        baseUrl = settings.BaseUrl;
        saveScreens = settings.SaveItemScreens;
        timer.Tick += async (_, _) => await TickAsync();
    }

    public bool Enabled { get => timer.Enabled; set => timer.Enabled = value; }

    async Task TickAsync()
    {
        if (busy || !Win32.TryGetActiveWindowOf("dota2", out var window)) return;
        busy = true;
        try
        {
            var targets = await http.GetFromJsonAsync<Targets>(baseUrl + "/detect/items/targets", Json);
            if (targets is not { InGame: true, Enemies.Count: > 0 }) return;

            // A new set of enemies (new match, or the draft got completed): load their ability icons.
            var key = string.Join(",", targets.Enemies.Select(e => $"{e.Id}:{e.Abilities.Count}"));
            if (reader is null || key != readerFor)
            {
                reader = await LoadIconsAsync(targets);
                readerFor = key;
                itemsReadAt.Clear();
            }
            if (reader.AbilityCount == 0) return;

            var strip = window with { Y = window.Bottom - EnemyItemReader.StripHeight(window.Height), Height = EnemyItemReader.StripHeight(window.Height) };
            var reading = await Task.Run(() =>
            {
                using var shot = HeroScreenWatcher.Capture(strip);
                if (saveScreens) SaveScreen(shot);
                return reader.Read(HeroScreenWatcher.ToPixels(shot), window.Height,
                    hero => !itemsReadAt.TryGetValue(hero, out var at) || DateTime.UtcNow - at > ReadItemsEvery);
            });
            if (reading is { Items.Count: > 0 })
            {
                itemsReadAt[reading.HeroId] = DateTime.UtcNow;
                using (await http.PostAsJsonAsync(baseUrl + "/detect/items", reading, Json)) { }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException
            or System.Runtime.InteropServices.ExternalException)
        {
            // The assistant isn't running, no internet, or the screen couldn't be read. Try again on the next tick.
        }
        finally { busy = false; }
    }

    /// <summary>The enemies' ability icons and all item icons, downloaded once from Valve's CDN and kept on disk.</summary>
    async Task<EnemyItemReader> LoadIconsAsync(Targets targets)
    {
        var result = new EnemyItemReader();
        foreach (var enemy in targets.Enemies)
            foreach (var ability in enemy.Abilities)
                if (await IconAsync(AbilityFolder, "abilities/", ability) is { } icon)
                    result.AddAbility(enemy.Id, icon);
        foreach (var item in targets.Items)
            if (await IconAsync(ItemFolder, "items/", item) is { } icon)
                result.AddItem(item, icon);
        return result;
    }

    async Task<PixelImage?> IconAsync(string folder, string cdnPath, string name)
    {
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".png");
        if (!File.Exists(path))
        {
            using var response = await http.GetAsync(CdnUrl + cdnPath + name + ".png");
            if (!response.IsSuccessStatusCode) return null; // no picture for this one (some talents, new items)
            var bytes = await response.Content.ReadAsByteArrayAsync();
            await File.WriteAllBytesAsync(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        try
        {
            using var picture = new Bitmap(path);
            return HeroScreenWatcher.ToPixels(picture);
        }
        catch (ArgumentException)
        {
            File.Delete(path); // not a picture; download it again next time
            return null;
        }
    }

    /// <summary>
    /// Off by default ("SaveItemScreens" in overlay.json). Keeps a few pictures of the bottom HUD in the settings folder,
    /// to check and tune the reader on your resolution and HUD.
    /// </summary>
    void SaveScreen(Bitmap shot)
    {
        if (DateTime.UtcNow - lastSaved < TimeSpan.FromSeconds(20)) return;
        lastSaved = DateTime.UtcNow;
        Directory.CreateDirectory(SavedScreenFolder);
        shot.Save(Path.Combine(SavedScreenFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}.png"), ImageFormat.Png);
        foreach (var old in Directory.GetFiles(SavedScreenFolder, "*.png").OrderDescending().Skip(MaxSavedScreens))
            File.Delete(old);
    }

    public void Dispose()
    {
        timer.Dispose();
        http.Dispose();
    }

    sealed record Targets(bool InGame, List<Enemy> Enemies, List<string> Items);
    sealed record Enemy(int Id, string Name, List<string> Abilities);
}
