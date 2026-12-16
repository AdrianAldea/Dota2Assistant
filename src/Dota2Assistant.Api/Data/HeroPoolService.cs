using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.OpenDota;
using Dota2Assistant.Core.State;

namespace Dota2Assistant.Api.Data;

/// <summary>
/// Keeps your hero pool up to date. Loads the saved pool at startup, then fetches it from OpenDota once a day.
/// The Steam id comes from Draft:SteamId, or from Dota 2 itself (GSI sends it once you're in a game or the hero picker).
/// </summary>
public sealed class HeroPoolService(
    HeroPool pool,
    OpenDotaClient openDota,
    DotaDataRepository data,
    GameStateStore game,
    DraftOptions options,
    TimeProvider clock,
    ILogger<HeroPoolService> log,
    FeatureSwitches? features = null) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(1);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(30);

    private readonly SemaphoreSlim _running = new(1, 1);
    private DateTimeOffset _nextTry;

    /// <summary>Why the pool is empty or old, for the Profile tab. Null when all is well.</summary>
    public string? Problem { get; private set; }

    /// <summary>The account to use: the one in settings, else the one Dota 2 reports.</summary>
    public long? AccountId =>
        HeroPool.ToAccountId(options.SteamId) ?? HeroPool.ToAccountId(game.Current?.Player?.Steamid);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await pool.LoadAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Could not read the saved hero pool: {Error}. It will be fetched again.", ex.Message);
        }

        using var timer = new PeriodicTimer(CheckEvery, clock);
        do
        {
            try
            {
                // Checked every minute, so the Settings tab's "Hero pool" switch works without a restart. Null = always on (tests).
                if (!(features?.IsOn(Feature.HeroPool) ?? options.UseHeroPool)) continue;
                if (AccountId is not { } account)
                {
                    Problem = "Waiting for your Steam id: start Dota 2, or set Draft:SteamId in appsettings.json.";
                    continue;
                }

                var current = pool.Current;
                var stale = current is null || current.AccountId != account || clock.GetUtcNow() - current.UpdatedAt > RefreshAfter;
                if (stale && data.IsLoaded && clock.GetUtcNow() >= _nextTry)
                    await RefreshAsync(account, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // An error that escapes a background service stops the whole assistant, so none may escape.
                _nextTry = clock.GetUtcNow() + RetryAfterFailure;
                log.LogError(ex, "Hero pool check failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Fetches the pool from OpenDota now. Returns false when it failed; <see cref="Problem"/> says why.</summary>
    public async Task<bool> RefreshAsync(long accountId, CancellationToken ct)
    {
        await _running.WaitAsync(ct);
        try
        {
            var records = await openDota.GetPlayerHeroesAsync(accountId, options.HeroPoolDays, ct);
            var profile = HeroPool.Build(accountId, records, data.GetHero, clock.GetUtcNow(), options.HeroPoolDays);
            await pool.SetAsync(profile, ct);

            // A private profile still answers, just with no games.
            Problem = profile.TotalGames == 0
                ? "OpenDota has no games for this account. In Dota 2, turn on Settings > Options > Social > Expose Public Match Data, then play a game."
                : null;
            log.LogInformation("Hero pool updated: {Heroes} heroes from {Games} games", profile.Heroes.Count, profile.TotalGames);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Network errors and timeouts, but also an odd answer or a locked hero-pool.json.
            _nextTry = clock.GetUtcNow() + RetryAfterFailure;
            Problem = $"Couldn't get your games from OpenDota: {ex.Message}";
            log.LogWarning("Hero pool update failed: {Error}", ex.Message);
            return false;
        }
        finally { _running.Release(); }
    }
}
