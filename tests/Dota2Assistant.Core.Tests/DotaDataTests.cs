using System.Text.Json;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Tests;

public class DotaDataTests
{
    // Shapes copied from real OpenDota responses (trimmed).
    private const string ItemPopularityJson = """
        {"start_game_items":{"11":18,"13":189,"44":56},"early_game_items":{"29":99,"50":88},
         "mid_game_items":{"1":92,"116":30},"late_game_items":{"116":48}}
        """;

    private const string ItemsJson = """
        {"blink":{"abilities":[],"hint":[],"id":1,"dname":"Blink Dagger","qual":"component","cost":2250,"components":null,"created":false},
         "black_king_bar":{"id":116,"dname":"Black King Bar","cost":4050,"components":["ogre_axe","mithril_hammer"],"created":true}}
        """;

    private const string MatchupsJson = """
        [{"hero_id":11,"games_played":293,"wins":146,"advantage":45},{"hero_id":86,"games_played":275,"wins":134,"advantage":44}]
        """;

    private static T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, OpenDotaClient.Json)!;

    [Fact]
    public void Item_popularity_is_ranked_by_count()
    {
        var build = DotaDataMapper.ToItemBuild(Parse<OdItemPopularity>(ItemPopularityJson));

        Assert.Equal(new[] { 13, 44, 11 }, build.Start.Select(i => i.ItemId));
        Assert.Equal(48, build.Late.Single().Count);
    }

    [Fact]
    public void Items_are_mapped_with_gsi_names()
    {
        var items = DotaDataMapper.ToItems(Parse<Dictionary<string, OdItem>>(ItemsJson));

        var blink = items.Single(i => i.Id == 1);
        Assert.Equal("item_blink", blink.GsiName);
        Assert.Equal("Blink Dagger", blink.DisplayName);
        Assert.Empty(blink.Components);
        Assert.Equal(new[] { "ogre_axe", "mithril_hammer" }, items.Single(i => i.Id == 116).Components);
    }

    [Fact]
    public void Matchup_win_rate_is_computed()
    {
        var matchups = DotaDataMapper.ToMatchups(Parse<List<OdMatchup>>(MatchupsJson));

        Assert.Equal(11, matchups[0].EnemyHeroId);
        Assert.Equal(146.0 / 293, matchups[0].WinRate, 6);
    }

    [Fact]
    public void Repository_finds_heroes_and_items_by_any_name()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData
        {
            Heroes = [new Hero { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe" }],
            Items = [new Item { Id = 1, Key = "blink", DisplayName = "Blink Dagger" }],
        });

        Assert.Equal(2, repo.FindHero("npc_dota_hero_axe")!.Id);
        Assert.Equal(2, repo.FindHero("axe")!.Id);
        Assert.Equal(2, repo.FindHero("AXE")!.Id);
        Assert.Equal(1, repo.FindItem("item_blink")!.Id);
        Assert.Equal(1, repo.FindItem("Blink Dagger")!.Id);
        Assert.Null(repo.FindHero("nobody"));
    }

    [Fact]
    public async Task Cache_round_trips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"d2a-{Guid.NewGuid()}.json");
        var cache = new DotaDataCache(path);
        var data = new DotaData
        {
            FetchedAt = DateTimeOffset.UnixEpoch,
            Heroes = [new Hero { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe" }],
            Matchups = new() { [2] = [new Matchup(1, 100, 60)] },
        };

        try
        {
            await cache.SaveAsync(data, CancellationToken.None);
            var loaded = (await cache.LoadAsync(CancellationToken.None))!;

            Assert.Equal("Axe", loaded.Heroes.Single().LocalizedName);
            Assert.Equal(new Matchup(1, 100, 60), loaded.Matchups[2].Single());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
