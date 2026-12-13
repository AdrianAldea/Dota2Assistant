using System.Text.Json;

namespace Dota2Assistant.Core.Detection;

/// <summary>A player found in Valve's realtime match stats. Team: 2 = Radiant, 3 = Dire.</summary>
public sealed record DetectedPlayer(int HeroId, int Team, string? Name);

/// <summary>
/// Parses the realtime stats JSON. The exact shape isn't documented for public matches, so this walks the
/// whole document and collects every object that has a hero id, taking the team from the object itself or
/// from the nearest parent that has one (e.g. teams[] { team_number, players[] { heroid } }).
/// </summary>
public static class RealtimeStats
{
    private static readonly string[] HeroKeys = ["heroid", "hero_id"];
    private static readonly string[] TeamKeys = ["team_number", "team", "team_id"];

    public static List<DetectedPlayer> FindPlayers(JsonElement root)
    {
        var players = new List<DetectedPlayer>();
        Walk(root, inheritedTeam: null, players);
        return players.DistinctBy(p => p.HeroId).ToList();
    }

    private static void Walk(JsonElement element, int? inheritedTeam, List<DetectedPlayer> players)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var team = ReadTeam(element) ?? inheritedTeam;
                if (ReadInt(element, HeroKeys) is > 0 and var heroId && team is not null)
                {
                    var name = element.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                    players.Add(new DetectedPlayer(heroId, team.Value, name));
                }
                foreach (var property in element.EnumerateObject())
                    Walk(property.Value, team, players);
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    Walk(item, inheritedTeam, players);
                break;
        }
    }

    // Dota's own team numbers are 2 (Radiant) and 3 (Dire). Some Valve APIs use 0/1 under "team" instead.
    private static int? ReadTeam(JsonElement obj)
    {
        foreach (var key in TeamKeys)
        {
            switch (ReadInt(obj, [key]))
            {
                case int t when t is 2 or 3: return t;
                case 0 when key == "team": return 2;
                case 1 when key == "team": return 3;
            }
        }
        return null;
    }

    private static int? ReadInt(JsonElement obj, string[] keys)
    {
        foreach (var key in keys)
        {
            if (!obj.TryGetProperty(key, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
            if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
        }
        return null;
    }

    /// <summary>GSI reports your team as "radiant"/"dire".</summary>
    public static int? TeamNumber(string? gsiTeamName) => gsiTeamName?.ToLowerInvariant() switch
    {
        "radiant" => 2,
        "dire" => 3,
        _ => null,
    };
}
