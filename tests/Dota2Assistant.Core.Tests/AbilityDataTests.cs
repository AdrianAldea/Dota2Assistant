using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Tests;

/// <summary>Hero abilities with Dota's own descriptions, used so the coach stops describing abilities from memory.</summary>
public class AbilityDataTests
{
    private const string DuelText = "Legion Commander and the target enemy hero are forced to attack each other for a short duration. " +
        "Neither hero can use items, and the target enemy hero cannot use abilities.";

    private static readonly Dictionary<string, OdHeroAbilities> HeroLists = new()
    {
        ["npc_dota_hero_legion_commander"] = new()
        {
            Abilities = ["legion_commander_overwhelming_odds", "legion_commander_press_the_attack", "legion_commander_moment_of_courage",
                         "generic_hidden", "legion_commander_duel"],
        },
        ["npc_dota_hero_axe"] = new() { Abilities = ["axe_berserkers_call", "axe_unknown_new", "axe_culling_blade"] },
    };

    private static readonly Dictionary<string, OdAbility> Texts = new()
    {
        ["legion_commander_overwhelming_odds"] = new() { Dname = "Overwhelming Odds", Desc = "Deals damage to enemies in an area." },
        ["legion_commander_press_the_attack"] = new() { Dname = "Press The Attack", Desc = "Removes debuffs and\n\ngives attack speed." },
        ["legion_commander_moment_of_courage"] = new() { Dname = "Moment of Courage", Desc = "Chance to counter attack." },
        ["legion_commander_duel"] = new() { Dname = "Duel", Desc = DuelText },
        ["axe_berserkers_call"] = new() { Dname = "Berserker's Call", Desc = "Taunts nearby enemies." },
        ["axe_unknown_new"] = new() { Dname = null, Desc = "No name yet." },
        ["axe_culling_blade"] = new() { Dname = "Culling Blade", Desc = "Kills an enemy below a health threshold." },
    };

    [Fact]
    public void Abilities_are_joined_with_their_texts_and_the_last_is_the_ultimate()
    {
        var all = DotaDataMapper.ToHeroAbilities(HeroLists, Texts);

        var lc = all["npc_dota_hero_legion_commander"];
        Assert.Equal(["Overwhelming Odds", "Press The Attack", "Moment of Courage", "Duel"], lc.Select(a => a.Name));
        Assert.Equal("legion_commander_duel", Assert.Single(lc, a => a.IsUltimate).Key);
        Assert.StartsWith("Legion Commander and the target enemy hero are forced to attack", lc[^1].Description);
    }

    [Fact]
    public void Hidden_slots_and_abilities_without_a_name_are_dropped()
    {
        var axe = DotaDataMapper.ToHeroAbilities(HeroLists, Texts)["npc_dota_hero_axe"];

        Assert.Equal(["Berserker's Call", "Culling Blade"], axe.Select(a => a.Name));
        Assert.True(axe[^1].IsUltimate);
    }

    [Fact]
    public void Line_breaks_in_descriptions_become_single_spaces()
    {
        var lc = DotaDataMapper.ToHeroAbilities(HeroLists, Texts)["npc_dota_hero_legion_commander"];

        Assert.Equal("Removes debuffs and gives attack speed.", lc[1].Description);
    }

    [Fact]
    public void Long_descriptions_are_cut_at_a_sentence()
    {
        var text = string.Concat(Enumerable.Repeat("This sentence explains part of the ability. ", 20));

        var cut = DotaDataMapper.ShortDescription(text);

        Assert.True(cut.Length <= DotaDataMapper.MaxDescriptionLength);
        Assert.EndsWith("ability.", cut);
    }

    [Fact]
    public void A_long_description_without_sentences_is_cut_with_an_ellipsis()
    {
        var cut = DotaDataMapper.ShortDescription(new string('a', 500));

        Assert.EndsWith("…", cut);
        Assert.True(cut.Length <= DotaDataMapper.MaxDescriptionLength + 1);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("  Short.  ", "Short.")]
    public void Short_descriptions_are_kept(string? text, string expected) =>
        Assert.Equal(expected, DotaDataMapper.ShortDescription(text));

    private static DotaDataRepository Repo()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData
        {
            Heroes =
            [
                new Hero { Id = 104, Name = "npc_dota_hero_legion_commander", LocalizedName = "Legion Commander", Roles = ["Carry"] },
                new Hero { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe", Roles = ["Initiator"] },
            ],
            HeroAbilities = DotaDataMapper.ToHeroAbilities(HeroLists, Texts),
        });
        return repo;
    }

    [Theory]
    [InlineData("104")]
    [InlineData("legion_commander")]
    [InlineData("Legion Commander")]
    [InlineData("npc_dota_hero_legion_commander")]
    public void Resolve_accepts_an_id_or_any_name(string input) => Assert.Equal(104, Repo().Resolve(input)?.Id);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("999")]
    [InlineData("Not A Hero")]
    public void Resolve_returns_null_for_unknown_or_empty(string? input) => Assert.Null(Repo().Resolve(input));

    [Fact]
    public void Abilities_are_found_by_hero_and_by_key()
    {
        var repo = Repo();

        Assert.Equal(4, repo.GetAbilities(repo.GetHero(104)!).Count);
        Assert.Equal("Duel", repo.FindAbility("legion_commander_duel")?.Name);
        Assert.Null(repo.FindAbility("generic_hidden"));
    }

    [Fact]
    public void Old_caches_without_abilities_still_work()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData { Heroes = [new Hero { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe" }] });

        Assert.Empty(repo.GetAbilities(repo.GetHero(2)!));
        Assert.Null(repo.FindAbility("axe_culling_blade"));
    }

    [Fact]
    public async Task Abilities_survive_the_disk_cache()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dota-{Guid.NewGuid():N}.json");
        try
        {
            var cache = new DotaDataCache(path);
            await cache.SaveAsync(new DotaData { HeroAbilities = DotaDataMapper.ToHeroAbilities(HeroLists, Texts) }, CancellationToken.None);

            var loaded = await cache.LoadAsync(CancellationToken.None);

            Assert.True(loaded!.HeroAbilities["npc_dota_hero_legion_commander"][^1].IsUltimate);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Game_plan_lists_my_abilities_and_the_enemy_ultimates_as_dota_describes_them()
    {
        var repo = Repo();
        var builder = new GamePlanBuilder(repo, new PickSuggester(repo, new DraftOptions()), new ItemSuggester(repo));

        var facts = builder.Build("Legion Commander", [], ["Axe"])!;
        var prompt = CoachPrompts.ForPlan(facts);

        Assert.Contains(facts.MyAbilities!, a => a.StartsWith("(ultimate) Duel: Legion Commander and the target", StringComparison.Ordinal));
        Assert.Equal("Culling Blade: Kills an enemy below a health threshold.", facts.Enemies[0].Ultimate);
        Assert.Contains("My abilities, as Dota describes them:", prompt);
        Assert.Contains("ultimate: Culling Blade", prompt);
        Assert.Contains("describe them only as written there", CoachPrompts.PlanSystem);
    }

    [Fact]
    public void Game_plan_without_ability_data_leaves_the_abilities_out()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData { Heroes = [new Hero { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe" }, new Hero { Id = 3, Name = "npc_dota_hero_bane", LocalizedName = "Bane" }] });
        var builder = new GamePlanBuilder(repo, new PickSuggester(repo, new DraftOptions()), new ItemSuggester(repo));

        var prompt = CoachPrompts.ForPlan(builder.Build("Axe", [], ["Bane"])!);

        Assert.DoesNotContain("My abilities", prompt);
        Assert.DoesNotContain("ultimate:", prompt);
    }

    // ---- Icon search must survive a flat picture ----

    private static PixelImage Flat(int w, int h, byte value) => new(w, h, Enumerable.Repeat(value, w * h * 4).ToArray());

    private static PixelImage Checker(int w, int h, int cell)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = (byte)(((x / cell) + (y / cell)) % 2 == 0 ? 230 : 20);
                var i = (y * w + x) * 4;
                px[i] = px[i + 1] = px[i + 2] = v;
                px[i + 3] = 255;
            }
        return new(w, h, px);
    }

    [Fact]
    public void A_flat_icon_is_refused_and_later_searches_still_work()
    {
        var search = new IconSearch();

        Assert.Equal(-1, search.Add(Flat(32, 32, 128)));
        var index = search.Add(Checker(32, 32, 8));
        var hits = search.Find(Checker(64, 32, 8), (0, 0, 64, 32), [(32.0, 32.0)]);

        Assert.Equal(0, index);
        Assert.Equal(1, search.Count);
        Assert.NotEmpty(hits);
        Assert.All(hits, h => Assert.Equal(0, h.Template));
    }

    [Fact]
    public void Enemy_item_reader_skips_flat_icons()
    {
        var reader = new EnemyItemReader();

        Assert.False(reader.AddAbility(2, Flat(64, 64, 10)));
        Assert.False(reader.AddItem("blink", Flat(88, 64, 200)));
        Assert.True(reader.AddAbility(2, Checker(64, 64, 16)));
        Assert.Equal(1, reader.AbilityCount);
        Assert.Equal(0, reader.ItemCount);
    }
}
