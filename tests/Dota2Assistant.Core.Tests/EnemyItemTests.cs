using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class EnemyItemTests
{
    // ---- Screen reading, on a made-up HUD: random icons drawn onto a noisy background at the HUD's size ----

    private const int Sf = 11, Lion = 26;

    /// <summary>A random but structured icon: blocks of different grey levels, like a small picture.</summary>
    private static PixelImage Icon(int seed, int width, int height)
    {
        var random = new Random(seed);
        var blocks = new int[8, 8];
        for (var y = 0; y < 8; y++) for (var x = 0; x < 8; x++) blocks[x, y] = random.Next(20, 235);
        var bgra = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var v = (byte)blocks[x * 8 / width, y * 8 / height];
                var p = (y * width + x) * 4;
                bgra[p] = v; bgra[p + 1] = v; bgra[p + 2] = v; bgra[p + 3] = 255;
            }
        return new PixelImage(width, height, bgra);
    }

    private static PixelImage Noise(int width, int height, int seed)
    {
        var random = new Random(seed);
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var v = (byte)random.Next(30, 60); // a dark HUD with a little grain
            bgra[i] = v; bgra[i + 1] = v; bgra[i + 2] = v; bgra[i + 3] = 255;
        }
        return new PixelImage(width, height, bgra);
    }

    /// <summary>Draws an icon scaled to w × h at (x, y), darkened by <paramref name="dim"/> (cooldown look).</summary>
    private static void Draw(PixelImage target, PixelImage icon, int x, int y, int w, int h, double dim = 1)
    {
        for (var ty = 0; ty < h; ty++)
            for (var tx = 0; tx < w; tx++)
            {
                var s = ((ty * icon.Height / h) * icon.Width + tx * icon.Width / w) * 4;
                var t = ((y + ty) * target.Width + x + tx) * 4;
                for (var c = 0; c < 3; c++) target.Bgra[t + c] = (byte)(icon.Bgra[s + c] * dim);
            }
    }

    private static readonly string[] SfAbilities = ["shadowraze1", "necromastery", "presence", "requiem"];
    private static readonly string[] LionAbilities = ["impale", "voodoo", "mana_drain", "finger"];
    private static readonly string[] ItemKeys = ["blink", "black_king_bar", "power_treads", "magic_wand", "bottle", "dagon", "aether_lens", "force_staff"];

    private static int Seed(string name) => name.Aggregate(17, (h, c) => h * 31 + c);

    private static EnemyItemReader Reader()
    {
        var reader = new EnemyItemReader();
        foreach (var a in SfAbilities) reader.AddAbility(Sf, Icon(Seed(a), 128, 128));
        foreach (var a in LionAbilities) reader.AddAbility(Lion, Icon(Seed(a), 128, 128));
        foreach (var i in ItemKeys) reader.AddItem(i, Icon(Seed(i), 88, 64));
        return reader;
    }

    /// <summary>The bottom of a window <paramref name="windowHeight"/> high with SF's abilities and some items, like the HUD.</summary>
    private static PixelImage Hud(int windowHeight, string[] abilities, string[] items)
    {
        var scale = windowHeight / 1440.0;
        var width = (int)(windowHeight * 16 / 9.0);
        var strip = Noise(width, EnemyItemReader.StripHeight(windowHeight), 1);
        int size = (int)(88 * scale), gap = (int)(6 * scale), top = (int)(150 * scale);
        var x = width / 2 - (abilities.Length * (size + gap)) / 2;
        foreach (var (a, i) in abilities.Select((a, i) => (a, i)))
            Draw(strip, Icon(Seed(a), 128, 128), x + i * (size + gap), top, size, size, dim: i == 1 ? 0.6 : 1);

        // Inventory: 2 rows of 3 to the right of the abilities.
        int itemH = (int)(62 * scale), itemW = (int)(itemH * 88 / 64.0), left = x + abilities.Length * (size + gap) + (int)(30 * scale);
        foreach (var (item, i) in items.Select((it, i) => (it, i)))
            Draw(strip, Icon(Seed(item), 88, 64), left + i % 3 * (itemW + gap), top - (int)(20 * scale) + i / 3 * (itemH + gap), itemW, itemH);
        return strip;
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(1080)]
    public void Reads_the_selected_enemy_and_its_items(int windowHeight)
    {
        var reading = Reader().Read(Hud(windowHeight, SfAbilities, ["blink", "black_king_bar", "power_treads", "magic_wand"]), windowHeight);

        Assert.NotNull(reading);
        Assert.Equal(Sf, reading.HeroId);
        Assert.Equal(["black_king_bar", "blink", "magic_wand", "power_treads"], reading.Items.Order());
    }

    [Fact]
    public void Nothing_when_no_enemy_is_selected()
    {
        // Abilities of a hero that isn't an enemy (your own hero): no reading, even with items next to them.
        Assert.Null(Reader().Read(Hud(1440, ["a", "b", "c", "d"], ["blink", "bottle"]), 1440));
    }

    [Fact]
    public void One_matching_ability_is_not_enough()
    {
        Assert.Null(Reader().Read(Hud(1440, ["a", "necromastery", "c", "d"], ["blink"]), 1440));
    }

    // ---- What the items mean ----

    [Fact]
    public void Log_keeps_the_first_time_an_item_was_seen_and_clears_on_a_new_match()
    {
        var log = new EnemyItemLog();
        Assert.Single(log.Record("1", new EnemyItemReading(Sf, ["blink"]), 840));
        Assert.Single(log.Record("1", new EnemyItemReading(Sf, ["blink", "item_black_king_bar"]), 900));
        Assert.Equal(840, log.Of(Sf).Single(s => s.ItemKey == "blink").FirstSeenClock);
        Assert.Equal(["Shadow Fiend: Blink Dagger (14:00), Black King Bar (15:00)"],
            log.Describe(_ => "Shadow Fiend", k => k == "blink" ? "Blink Dagger" : "Black King Bar"));

        log.Record("2", new EnemyItemReading(Lion, ["blink"]), 60);
        Assert.Equal(Lion, Assert.Single(log.All).HeroId);
    }

    [Fact]
    public void Enemy_items_add_counter_items()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData
        {
            Heroes = [new() { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe" }, new() { Id = Sf, Name = "npc_dota_hero_nevermore", LocalizedName = "Shadow Fiend" }],
            Items =
            [
                new() { Id = 1, Key = "blink", DisplayName = "Blink Dagger", Cost = 2250 },
                new() { Id = 98, Key = "orchid", DisplayName = "Orchid Malevolence", Cost = 3275 },
                new() { Id = 96, Key = "sheepstick", DisplayName = "Scythe of Vyse", Cost = 5200 },
            ],
        });
        var suggester = new ItemSuggester(repo);
        var request = new ItemRequest { Hero = "Axe", GameTime = 900, Enemies = ["Shadow Fiend"] };

        Assert.DoesNotContain(suggester.Suggest(request)!.Items, i => i.Key == "orchid");

        var withItems = suggester.Suggest(request with { EnemyItems = [new EnemyItem(Sf.ToString(), "blink")] })!;
        var orchid = Assert.Single(withItems.Items, i => i.Key == "orchid");
        Assert.Contains(orchid.Reasons, r => r.Contains("Shadow Fiend's Blink Dagger"));
        Assert.Contains("escapes (Blink Dagger)", withItems.EnemyThreats.Single().Threats);
    }

    [Fact]
    public void Dagon_levels_are_magic_damage() =>
        Assert.Equal([Threat.MagicBurst], EnemyItemThreats.For("item_dagon_3"));

    [Fact]
    public void A_new_big_enemy_item_gives_a_tip_once()
    {
        var rules = new LiveTipRules();
        var state = new GameState
        {
            Map = new MapState { Matchid = "1", ClockTime = 900, GameState = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS" },
            Hero = new HeroState { Name = "npc_dota_hero_axe", Level = 10, Alive = true },
        };
        var news = new EnemyItemNews("Shadow Fiend", "Blink Dagger", 2250, 860, ["escapes"], ["Orchid Malevolence", "Scythe of Vyse"]);
        var context = new LiveContext("Axe", [], [], _ => null, [news]);

        var tip = Assert.Single(rules.Observe(state, context), t => t.Kind == TipKind.EnemyItem);
        Assert.Equal("Shadow Fiend has Blink Dagger. Consider Orchid Malevolence.", tip.Fallback);
        Assert.Contains("first seen at 14:20", tip.Facts[0]);
        rules.MarkGiven(tip);
        Assert.DoesNotContain(rules.Observe(state, context), t => t.Kind == TipKind.EnemyItem);

        // Seen long ago: no tip.
        var old = new LiveContext("Axe", [], [], _ => null, [news with { Item = "Butterfly", FirstSeenClock = 300 }]);
        Assert.DoesNotContain(new LiveTipRules().Observe(state, old), t => t.Kind == TipKind.EnemyItem);
    }

    [Fact]
    public void Questions_get_the_seen_enemy_items()
    {
        var state = new GameState { Hero = new HeroState { Name = "npc_dota_hero_axe", Level = 10 }, Map = new MapState { ClockTime = 900 } };
        var facts = GameQuestion.Facts(state, null, [], [], [], n => n, ["Shadow Fiend: Blink Dagger (14:00)"]);
        Assert.Contains("Enemy items seen on screen (first seen at): Shadow Fiend: Blink Dagger (14:00).", facts);
        Assert.DoesNotContain(facts, f => f.StartsWith("Dota doesn't tell us enemy items", StringComparison.Ordinal));
    }
}
