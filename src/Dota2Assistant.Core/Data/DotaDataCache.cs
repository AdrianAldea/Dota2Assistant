using System.Text.Json;

namespace Dota2Assistant.Core.Data;

/// <summary>Saves and loads <see cref="DotaData"/> as a JSON file, so the app works offline after the first download.</summary>
public sealed class DotaDataCache(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public string Path { get; } = path;

    public static string DefaultPath() =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Dota2Assistant", "dota-data.json");

    public async Task<DotaData?> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(Path))
            return null;

        await using var stream = File.OpenRead(Path);
        return await JsonSerializer.DeserializeAsync<DotaData>(stream, Json, ct);
    }

    public async Task SaveAsync(DotaData data, CancellationToken ct)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);

        // Write to a temp file first so a crash mid-write never corrupts the existing cache.
        var temp = Path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, data, Json, ct);

        File.Move(temp, Path, overwrite: true);
    }
}
