using System.Text.Json;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Detection;

public sealed class DetectionOptions
{
    public const string Section = "Detection";

    /// <summary>Experimental, so off by default.</summary>
    public bool Enabled { get; set; }

    /// <summary>The Dota 2 install folder (the one that contains "game").</summary>
    public string DotaPath { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta";

    /// <summary>Steam Web API key from https://steamcommunity.com/dev/apikey</summary>
    public string? SteamApiKey { get; set; }

    /// <summary>{key} and {server} are replaced.</summary>
    public string UrlTemplate { get; set; } =
        "https://api.steampowered.com/IDOTA2MatchStats_570/GetRealtimeStats/v1/?key={key}&server_steam_id={server}";

    public int PollSeconds { get; set; } = 10;

    public string ServerLogPath => Path.Combine(DotaPath, "game", "dota", "server_log.txt");
}

/// <summary>What the last detection attempt saw, for /detect/status.</summary>
public sealed record DetectionStatus(
    bool Enabled,
    DateTimeOffset? LastCheck,
    string Message,
    string? ServerSteamId,
    IReadOnlyList<string> Enemies,
    IReadOnlyList<string> Allies,
    string? RawResponseStart);

/// <summary>
/// EXPERIMENTAL. Fills in the enemy (and allied) heroes automatically:
///   server_log.txt → game server id → Valve realtime match stats → heroes per team → saved draft.
/// Valve does not document this for public matches, so /detect/status shows what came back to help adjust it.
/// Manual entry on the draft page always keeps working.
/// </summary>
public sealed class EnemyDetectionService(
    DetectionOptions options,
    GameStateStore game,
    CurrentDraft draft,
    DotaDataRepository data,
    IHttpClientFactory httpFactory,
    ILogger<EnemyDetectionService> log) : BackgroundService
{
    private static readonly HashSet<string> ActivePhases =
    [
        "DOTA_GAMERULES_STATE_HERO_SELECTION", "DOTA_GAMERULES_STATE_STRATEGY_TIME",
        "DOTA_GAMERULES_STATE_PRE_GAME", "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS",
    ];

    private string? _lastApplied;

    public DetectionStatus Status { get; private set; } = new(false, null, "Disabled. Set Detection:Enabled to true.", null, [], [], null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
            return;

        if (string.IsNullOrWhiteSpace(options.SteamApiKey) && options.UrlTemplate.Contains("{key}"))
        {
            Status = Status with { Enabled = true, Message = "No Steam Web API key. Set Detection:SteamApiKey (https://steamcommunity.com/dev/apikey)." };
            log.LogWarning("Enemy detection is enabled but Detection:SteamApiKey is missing");
            return;
        }

        log.LogInformation("Enemy detection is on (experimental). Watching {Path}", options.ServerLogPath);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.PollSeconds)));
        do
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                Report($"Error: {ex.Message}");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        var state = game.Current;
        var phase = state?.Map?.GameState;
        if (phase is null || !ActivePhases.Contains(phase))
        {
            Report("Waiting for a match (hero selection or later).");
            return;
        }

        if (!File.Exists(options.ServerLogPath))
        {
            Report($"server_log.txt not found at {options.ServerLogPath}. Check Detection:DotaPath.");
            return;
        }

        var serverId = ServerLog.LatestServerSteamId(ServerLog.ReadTail(options.ServerLogPath));
        if (serverId is null)
        {
            Report("No game server in server_log.txt (local bot games have none).");
            return;
        }

        var url = options.UrlTemplate
            .Replace("{key}", Uri.EscapeDataString(options.SteamApiKey ?? ""))
            .Replace("{server}", serverId.Value.ToString());

        using var response = await httpFactory.CreateClient("steam").GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        var preview = body.Length > 600 ? body[..600] + "…" : body;

        if (!response.IsSuccessStatusCode)
        {
            Report($"Realtime stats returned {(int)response.StatusCode}. They can take a minute after the match starts.", serverId, preview);
            return;
        }

        using var doc = JsonDocument.Parse(body);
        var players = RealtimeStats.FindPlayers(doc.RootElement);
        var myTeam = RealtimeStats.TeamNumber(state?.Player?.TeamName);
        if (players.Count == 0 || myTeam is null)
        {
            Report(players.Count == 0 ? "No heroes in the response yet." : "Your team is unknown yet (waiting for GSI).", serverId, preview);
            return;
        }

        var myHeroId = state?.Hero?.Name is { Length: > 0 } heroName ? data.FindHero(heroName)?.Id : null;
        var enemies = players.Where(p => p.Team != myTeam).Select(p => p.HeroId).ToList();
        var allies = players.Where(p => p.Team == myTeam && p.HeroId != myHeroId).Select(p => p.HeroId).ToList();

        // Only save what's new since the last check, so a correction made on the draft page isn't undone every few seconds.
        var detected = string.Join(",", enemies.Concat([-1]).Concat(allies));
        if (detected != _lastApplied && enemies.Count > 0)
        {
            _lastApplied = detected;
            draft.Set(draft.State with { Enemies = enemies.Select(Id).ToList(), Allies = allies.Select(Id).ToList(), Source = "detected" });
            log.LogInformation("Detected enemies: {Enemies}", string.Join(", ", enemies.Select(Name)));
        }

        Report($"Found {enemies.Count} enemy and {allies.Count} allied heroes.", serverId, preview,
            enemies.Select(Name).ToList(), allies.Select(Name).ToList());
    }

    private static string Id(int heroId) => heroId.ToString();

    private string Name(int heroId) => data.GetHero(heroId)?.LocalizedName ?? $"#{heroId}";

    private void Report(string message, ulong? serverId = null, string? raw = null,
        IReadOnlyList<string>? enemies = null, IReadOnlyList<string>? allies = null) =>
        Status = new DetectionStatus(true, DateTimeOffset.UtcNow, message, serverId?.ToString(), enemies ?? [], allies ?? [], raw);
}
