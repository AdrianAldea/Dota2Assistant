using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;

namespace Dota2Assistant.Core.Tests;

public class PickSuggesterTests
{
    private const int AntiMage = 1, Axe = 2, Bane = 3, Necrophos = 36, Silencer = 75;

    private static Hero H(int id, string key, string name, params string[] roles) =>
        new() { Id = id, Name = "npc_dota_hero_" + key, LocalizedName = name, Roles = roles, PubPicks = 1000, PubWins = 500 };

    // Every hero wins 50% against everyone, except Necrophos who wins 65% against Anti-Mage.
    private static DotaDataRepository Repo()
    {
        var heroes = new List<Hero>
        {
            H(AntiMage, "antimage", "Anti-Mage", "Carry"),
            H(Axe, "axe", "Axe", "Initiator"),
            H(Bane, "bane", "Bane", "Support"),
            H(Necrophos, "necrolyte", "Necrophos", "Carry"),
            H(Silencer, "silencer", "Silencer", "Support"),
        };

        var matchups = heroes.ToDictionary(h => h.Id, h => heroes
            .Where(e => e.Id != h.Id)
            .Select(e => (h.Id, e.Id) switch
            {
                (Necrophos, AntiMage) => new Matchup(e.Id, 400, 260),
                (AntiMage, Necrophos) => new Matchup(e.Id, 400, 140),
                _ => new Matchup(e.Id, 200, 100),
            }).ToList());

        var repo = new DotaDataRepository();
        repo.Replace(new DotaData { Heroes = heroes, Matchups = matchups });
        return repo;
    }

    [Fact]
    public void Strong_counter_ranks_first()
    {
        var result = new PickSuggester(Repo(), new DraftOptions()).Suggest(new DraftRequest { Enemies = ["Anti-Mage"] });

        Assert.Equal(Necrophos, result.Picks[0].Hero.Id);
        Assert.True(result.Picks[0].CounterScore > 0.05);
        Assert.Contains("Anti-Mage", result.Picks[0].Reason);
    }

    [Fact]
    public void Picked_and_banned_heroes_are_never_suggested()
    {
        var result = new PickSuggester(Repo(), new DraftOptions()).Suggest(new DraftRequest
        {
            Enemies = ["antimage"],
            Allies = ["Axe"],
            Banned = ["npc_dota_hero_necrolyte"],
        });

        var ids = result.Picks.Select(p => p.Hero.Id).ToList();
        Assert.DoesNotContain(AntiMage, ids);
        Assert.DoesNotContain(Axe, ids);
        Assert.DoesNotContain(Necrophos, ids);
    }

    [Fact]
    public void Role_filter_and_comfort_bonus_apply()
    {
        var options = new DraftOptions { ComfortHeroes = ["Silencer"], ComfortBonus = 0.05 };

        var result = new PickSuggester(Repo(), options).Suggest(new DraftRequest { Enemies = ["Axe"], Role = "support" });

        Assert.All(result.Picks, p => Assert.Contains(p.Hero.Id, new[] { Bane, Silencer }));
        Assert.Equal(Silencer, result.Picks[0].Hero.Id);
        Assert.True(result.Picks[0].IsComfort);
    }

    [Fact]
    public void Unknown_heroes_are_reported()
    {
        var result = new PickSuggester(Repo(), new DraftOptions()).Suggest(new DraftRequest { Enemies = ["Anti-Mage", "Nobody"] });

        Assert.Equal(new[] { "Nobody" }, result.UnknownHeroes);
        Assert.Single(result.Enemies);
    }

    [Fact]
    public void Few_games_count_less_than_many()
    {
        var repo = Repo();
        var data = repo.Data;
        // Bane: 10 games at 80% vs Anti-Mage. Necrophos: 400 games at 65%.
        data.Matchups[Bane] = [new Matchup(AntiMage, 10, 8), .. data.Matchups[Bane].Where(m => m.EnemyHeroId != AntiMage)];
        repo.Replace(data);

        var result = new PickSuggester(repo, new DraftOptions()).Suggest(new DraftRequest { Enemies = ["Anti-Mage"] });

        Assert.Equal(Necrophos, result.Picks[0].Hero.Id);
    }
}
