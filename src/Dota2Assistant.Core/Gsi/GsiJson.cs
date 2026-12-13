using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dota2Assistant.Core.Gsi;

public static class GsiJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        // GSI sometimes sends numbers as strings (e.g. matchid); be lenient.
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static GameState? Parse(string json) => JsonSerializer.Deserialize<GameState>(json, Options);
}
