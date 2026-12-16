using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Tests;

public class HeroPoolTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    private static Hero H(int id, string key, string name, params string[] roles) =>
        new() { Id = id, Name = "npc_dota_hero_" + key, LocalizedName = name, Roles = roles, PubPicks = 1000, PubWins = 500 };

    private static readonly Dictionary<int, Hero> Heroes = new()
    {
        [1] = H(1, "antimage", "Anti-Mage", "Carry"),
        [2] = H(2, "axe", "Axe", "Initiator"),
        [3] = H(3, "bane", "Bane", "Support"),
        [4] = H(4, "bloodseeker", "Bloodseeker", "Carry"),
    };

    private static OdPlayerHero R(int hero, int games, int wins, int daysAgo = 2) =>
        new() { HeroId = hero, Games = games, Win = wins, LastPlayed = Now.AddDays(-daysAgo).ToUnixTimeSeconds() };

    private static HeroProfile Build(params OdPlayerHero[] records) =>
        HeroPool.Build(123, records, id => Heroes.GetValueOrDefault(id), Now, 180);

    [Theory]
    [InlineData("76561198012345678", 52079950L)]
    [InlineData("52079950", 52079950L)]
    [InlineData("", null)]
    [InlineData("abc", null)]
    public void Steam_id_64_becomes_account_id(string input, long? expected) =>
        Assert.Equal(expected, HeroPool.ToAccountId(input));

    [Fact]
    public void Many_games_and_wins_weigh_more_than_few()
    {
        var p = Build(R(1, 60, 36), R(2, 6, 4), R(3, 40, 16));

        var am = p.Heroes.Single(h => h.HeroId == 1);
        var axe = p.Heroes.Single(h => h.HeroId == 2);
        var bane = p.Heroes.Single(h => h.HeroId == 3);
        Assert.Equal("Anti-Mage", p.Heroes[0].LocalizedName);
        Assert.True(am.Weight > 0.9, $"60 games at 60% should be near the full bonus, was {am.Weight}");
        Assert.True(axe.Weight < am.Weight / 2, "6 games is a weak signal");
        Assert.True(bane.Weight < 0.5, "40% over 40 games should earn little bonus");
        Assert.Equal(106, p.TotalGames);
    }

    [Fact]
    public void Rare_unknown_and_unplayed_heroes_are_left_out()
    {
        var p = Build(R(1, 4, 4), R(999, 50, 30), R(3, 0, 0), R(2, 20, 10));

        Assert.Equal([2], p.Heroes.Select(h => h.HeroId));
        Assert.Equal(74, p.TotalGames); // unknown hero still counts as games played
    }

    [Fact]
    public void Heroes_not_played_for_months_count_half()
    {
        var fresh = Build(R(1, 30, 18)).Heroes[0].Weight;
        var rusty = Build(R(1, 30, 18, daysAgo: 120)).Heroes[0].Weight;
        Assert.Equal(fresh / 2, rusty, 2);
    }

    [Fact]
    public async Task Saves_and_loads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pool-{Guid.NewGuid()}.json");
        try
        {
            await new HeroPool(path).SetAsync(Build(R(1, 30, 18)), default);
            var loaded = new HeroPool(path);
            await loaded.LoadAsync(default);
            Assert.Equal(30, loaded.Get(1)?.Games);
            Assert.Null(loaded.Get(2));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Pool_heroes_rank_higher_in_pick_suggestions()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData { Heroes = [.. Heroes.Values] });
        var pool = new HeroPool(Path.Combine(Path.GetTempPath(), $"pool-{Guid.NewGuid()}.json"));
        await pool.SetAsync(Build(R(4, 60, 36)), default);
        try
        {
            var picks = new PickSuggester(repo, new DraftOptions(), pool).Suggest(new DraftRequest { Enemies = ["Axe"] }).Picks;
            Assert.Equal("Bloodseeker", picks[0].Hero.LocalizedName);
            Assert.True(picks[0].IsComfort);
            Assert.Contains("your hero: 60 games, 60% won", picks[0].Reason);

            // Heroes typed in on the page get the full bonus, and pool heroes keep theirs.
            picks = new PickSuggester(repo, new DraftOptions(), pool).Suggest(new DraftRequest { Enemies = ["Axe"], ComfortHeroes = ["Bane"] }).Picks;
            Assert.True(picks.Single(p => p.Hero.LocalizedName == "Bane").IsComfort);
            Assert.True(picks.Single(p => p.Hero.LocalizedName == "Bloodseeker").IsComfort);

            // Turned off in settings.
            picks = new PickSuggester(repo, new DraftOptions { UseHeroPool = false }, pool).Suggest(new DraftRequest { Enemies = ["Axe"] }).Picks;
            Assert.All(picks, p => Assert.False(p.IsComfort));
            // The Settings tab's switch wins over Draft:UseHeroPool, both ways, and works without a restart.
            var switches = new Dota2Assistant.Core.Features.FeatureSwitches();
            var suggester = new PickSuggester(repo, new DraftOptions { UseHeroPool = false }, pool, switches);
            Assert.True(suggester.Suggest(new DraftRequest { Enemies = ["Axe"] }).Picks[0].IsComfort);
            switches.Set(Dota2Assistant.Core.Features.Feature.HeroPool, false);
            picks = suggester.Suggest(new DraftRequest { Enemies = ["Axe"], ComfortHeroes = ["Bane"] }).Picks;
            Assert.False(picks.Single(p => p.Hero.LocalizedName == "Bloodseeker").IsComfort);
            // Heroes typed in on the page are not part of the hero pool, so they keep their bonus.
            Assert.True(picks.Single(p => p.Hero.LocalizedName == "Bane").IsComfort);
        }
        finally { File.Delete(pool.Path); }
    }

    [Fact]
    public void Profile_prompt_lists_heroes_and_roles()
    {
        var text = HeroPoolPrompts.ForProfile(Build(R(1, 60, 36, daysAgo: 0), R(3, 20, 8, daysAgo: 30)), Now);
        Assert.Contains("Anti-Mage (Carry): 60 games, 60% won, last played recently", text);
        Assert.Contains("Bane (Support): 20 games, 40% won, last played 30 days ago", text);
        Assert.Contains("Carry 60, Support 20", text);
    }
}
