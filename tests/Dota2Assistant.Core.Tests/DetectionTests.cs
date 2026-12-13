using System.Text.Json;
using Dota2Assistant.Core.Detection;

namespace Dota2Assistant.Core.Tests;

public class DetectionTests
{
    [Fact]
    public void Latest_server_id_is_taken_from_the_last_match_line()
    {
        const string log = """
            12/13/2026 - 15:00:00: =[A:1:1111:1] (Lobby 1 DOTA_GAMEMODE_ALL_DRAFT 0:[U:1:5])
            12/13/2026 - 16:10:02: loopback (Lobby 0 DOTA_GAMEMODE_ALL_DRAFT 0:[U:1:111111])
            12/13/2026 - 17:00:00: =[A:1:3254711300:24345] (Lobby 27531235466263561 DOTA_GAMEMODE_ALL_DRAFT 0:[U:1:111111] 1:[U:1:222])
            """;

        Assert.Equal(ServerLog.ToSteamId64(3254711300, 24345), ServerLog.LatestServerSteamId(log));
    }

    [Fact]
    public void No_server_in_local_games() =>
        Assert.Null(ServerLog.LatestServerSteamId("12/13/2026 - 16:10:02: loopback (Lobby 0 DOTA_GAMEMODE_ALL_DRAFT)"));

    [Fact]
    public void Steam_id_conversion_matches_the_bit_layout()
    {
        // universe 1 << 56 | anon game server 4 << 52 | instance << 32 | account
        Assert.Equal(90176556780942340UL, ServerLog.ToSteamId64(3254711300, 24345));
    }

    [Fact]
    public void Players_inherit_the_team_from_their_parent()
    {
        using var doc = JsonDocument.Parse("""
            {"match":{"matchid":"8123"},
             "teams":[{"team_number":2,"players":[{"name":"me","heroid":"2"},{"name":"ally","heroid":"26"},{"name":"not picked","heroid":"0"}]},
                      {"team_number":3,"players":[{"name":"e1","heroid":"32"},{"name":"e2","heroid":44}]}],
             "buildings":[{"team":2,"type":0}]}
            """);

        var players = RealtimeStats.FindPlayers(doc.RootElement);

        Assert.Equal(4, players.Count);
        Assert.Contains(new DetectedPlayer(32, 3, "e1"), players);
        Assert.Contains(new DetectedPlayer(26, 2, "ally"), players);
        Assert.DoesNotContain(0, players.Select(p => p.HeroId));
    }

    [Fact]
    public void Zero_one_team_numbers_are_mapped()
    {
        using var doc = JsonDocument.Parse("""{"players":[{"hero_id":42,"team":0},{"hero_id":7,"team":1}]}""");

        var players = RealtimeStats.FindPlayers(doc.RootElement);

        Assert.Contains(new DetectedPlayer(42, 2, null), players);
        Assert.Contains(new DetectedPlayer(7, 3, null), players);
    }

    [Theory]
    [InlineData("radiant", 2)]
    [InlineData("Dire", 3)]
    public void Gsi_team_names_map_to_team_numbers(string name, int expected) =>
        Assert.Equal(expected, RealtimeStats.TeamNumber(name));
}
