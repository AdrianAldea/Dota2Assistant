using System.Net;
using System.Text;
using Dota2Assistant.Api.Coach;
using Dota2Assistant.Api.Data;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.OpenDota;
using Dota2Assistant.Core.State;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Dota2Assistant.Api.Tests;

/// <summary>
/// An error that escapes a background service stops the whole assistant (the .NET default). These tests make each
/// service meet the errors it used to let through, and check it keeps running.
/// </summary>
public class BackgroundServiceTests
{
    // ---- Fakes ----

    private sealed class FakeOpenDota(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<string> _requests = [];
        public List<string> Requests { get { lock (_lock) return [.. _requests]; } }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (_lock) _requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static OpenDotaClient Client(HttpMessageHandler handler, TimeProvider clock)
    {
        var options = new OpenDotaOptions { MinRequestInterval = TimeSpan.Zero };
        return new OpenDotaClient(new HttpClient(handler) { BaseAddress = new Uri(options.BaseUrl) }, options, clock);
    }

    private static string TempFile(string name) => Path.Combine(Path.GetTempPath(), $"d2a-{Guid.NewGuid():N}-{name}");

    /// <summary>Moves the fake clock in small steps, giving the service time to run after each one, until done.</summary>
    private static async Task RunUntil(FakeTimeProvider time, Func<bool> done, TimeSpan step, int maxSteps = 200)
    {
        for (var i = 0; i < maxSteps && !done(); i++)
        {
            time.Advance(step);
            await Task.Delay(10);
        }
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "the service didn't get there");
    }

    private static GameStateStore PostGame(long matchId)
    {
        var store = new GameStateStore();
        store.Update(new GameState
        {
            Map = new MapState { Matchid = matchId.ToString(), GameState = "DOTA_GAMERULES_STATE_POST_GAME" },
            Player = new PlayerState { Steamid = "76561198000000005" },
            Hero = new HeroState { Name = "npc_dota_hero_legion_commander" },
        }, "{}", DateTimeOffset.UtcNow);
        return store;
    }

    private static DotaDataRepository Repo()
    {
        var repo = new DotaDataRepository();
        repo.Replace(TestData.Data());
        return repo;
    }

    private const string UnparsedMatch = """
        {"match_id":42,"duration":1800,"radiant_win":true,"start_time":1765900000,
         "players":[{"account_id":39734277,"hero_id":104,"isRadiant":true,"kills":1,"deaths":1,"assists":1}]}
        """;

    private static (PostMatchReviewService Service, string Path) ReviewService(FakeOpenDota openDota, FakeTimeProvider time,
        ICoachLlm llm, GameStateStore game, FeatureSwitches? features = null)
    {
        var path = TempFile("reviews.json");
        var repo = Repo();
        var reviewer = new MatchReviewer(Client(openDota, time), new MatchFactsBuilder(repo), new ReviewStore(path), llm, time);
        var service = new PostMatchReviewService(reviewer, llm, new CoachOptions(), game, repo, time,
            NullLogger<PostMatchReviewService>.Instance, features);
        return (service, path);
    }

    // ---- Post-match reviews ----

    [Fact]
    public async Task Review_service_survives_an_odd_opendota_answer()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        // "null" makes the OpenDota client throw InvalidOperationException: not a network error.
        var openDota = new FakeOpenDota(_ => Json("null"));
        var (service, path) = ReviewService(openDota, time, new FakeCoach(), PostGame(42));
        try
        {
            await service.StartAsync(CancellationToken.None);
            await RunUntil(time, () => service.Pending.FirstOrDefault()?.Status.StartsWith("Last try failed", StringComparison.Ordinal) == true,
                TimeSpan.FromSeconds(15));

            Assert.False(service.ExecuteTask!.IsCompleted);
            await service.StopAsync(CancellationToken.None);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Review_service_asks_opendota_to_parse_a_replay_only_once()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var openDota = new FakeOpenDota(r => r.Method == HttpMethod.Post ? Json("{}") : Json(UnparsedMatch));
        var (service, path) = ReviewService(openDota, time, new FakeCoach(), PostGame(42));
        try
        {
            await service.StartAsync(CancellationToken.None);
            // Three tries: at 2, 5 and 8 minutes after the match.
            await RunUntil(time, () => openDota.Requests.Count(r => r.StartsWith("GET", StringComparison.Ordinal)) >= 3, TimeSpan.FromSeconds(15));

            Assert.Single(openDota.Requests, r => r == "POST /api/request/42");
            Assert.Equal("Waiting for OpenDota to parse the replay", service.Pending.Single().Status);
            await service.StopAsync(CancellationToken.None);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Review_service_writes_the_review_once_the_match_is_there()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var parsed = UnparsedMatch.Replace("\"match_id\":42,", "\"match_id\":42,\"version\":21,");
        var openDota = new FakeOpenDota(_ => Json(parsed));
        var coach = new FakeCoach { Answer = (_, _) => "Problem: died once. Fix: ward more." };
        var (service, path) = ReviewService(openDota, time, coach, PostGame(42));
        try
        {
            await service.StartAsync(CancellationToken.None);
            await RunUntil(time, () => File.Exists(path) && service.Pending.Count == 0, TimeSpan.FromSeconds(15));

            var saved = await new ReviewStore(path).LoadAsync(CancellationToken.None);
            Assert.Equal("Legion Commander", Assert.Single(saved).Hero);
            await service.StopAsync(CancellationToken.None);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Review_service_stays_off_when_the_coach_isnt_set_up()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var openDota = new FakeOpenDota(_ => Json(UnparsedMatch));
        var (service, path) = ReviewService(openDota, time, new FakeCoach { Configured = false }, PostGame(42));

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        time.Advance(TimeSpan.FromMinutes(10));

        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
        Assert.Empty(openDota.Requests);
        Assert.False(File.Exists(path));
    }

    // ---- Hero pool ----

    [Fact]
    public async Task Hero_pool_service_survives_a_file_it_cant_write()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        // The pool's file path is a folder, so saving fails with an IO error.
        var folder = Directory.CreateTempSubdirectory("d2a-pool-").FullName;
        var openDota = new FakeOpenDota(_ => Json("""[{"hero_id":104,"games":40,"win":24,"last_played":1765900000}]"""));
        var service = new HeroPoolService(new HeroPool(folder), Client(openDota, time), Repo(), new GameStateStore(),
            new DraftOptions { SteamId = "39734277" }, time, NullLogger<HeroPoolService>.Instance);
        try
        {
            await service.StartAsync(CancellationToken.None);
            await RunUntil(time, () => service.Problem is not null, TimeSpan.FromSeconds(1));

            Assert.False(service.ExecuteTask!.IsCompleted);
            await service.StopAsync(CancellationToken.None);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task Hero_pool_service_waits_for_a_steam_id()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var openDota = new FakeOpenDota(_ => Json("[]"));
        var service = new HeroPoolService(new HeroPool(TempFile("pool.json")), Client(openDota, time), Repo(), new GameStateStore(),
            new DraftOptions(), time, NullLogger<HeroPoolService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await RunUntil(time, () => service.Problem is not null, TimeSpan.FromSeconds(1));

        Assert.StartsWith("Waiting for your Steam id", service.Problem);
        Assert.Empty(openDota.Requests);
        await service.StopAsync(CancellationToken.None);
    }

    // ---- Hero data refresh ----

    [Fact]
    public async Task Data_refresh_fetches_only_the_abilities_for_an_older_cache()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var openDota = new FakeOpenDota(r => r.RequestUri!.AbsolutePath switch
        {
            "/api/constants/hero_abilities" => Json("""{"npc_dota_hero_axe":{"abilities":["axe_berserkers_call","generic_hidden","axe_culling_blade"]}}"""),
            "/api/constants/abilities" => Json("""{"axe_berserkers_call":{"dname":"Berserker's Call","desc":"Taunts."},"axe_culling_blade":{"dname":"Culling Blade","desc":"Executes."}}"""),
            _ => Json("[]", HttpStatusCode.InternalServerError),
        });
        var repo = new DotaDataRepository();
        repo.Replace(TestData.Data() with { HeroAbilities = [], FetchedAt = time.GetUtcNow() });
        var path = TempFile("dota-data.json");
        var cache = new DotaDataCache(path);
        var client = Client(openDota, time);
        var updater = new DotaDataUpdater(client, repo, cache, time, NullLogger<DotaDataUpdater>.Instance);
        var service = new DotaDataRefreshService(cache, repo, updater, new OpenDotaOptions(), time, NullLogger<DotaDataRefreshService>.Instance);
        try
        {
            await service.StartAsync(CancellationToken.None);
            await RunUntil(time, () => repo.Data.HeroAbilities.Count > 0, TimeSpan.FromSeconds(1));

            Assert.Equal("Culling Blade", repo.FindAbility("axe_culling_blade")?.Name);
            Assert.Equal(["GET /api/constants/hero_abilities", "GET /api/constants/abilities"], openDota.Requests);
            Assert.True((await cache.LoadAsync(CancellationToken.None))!.HeroAbilities.ContainsKey("npc_dota_hero_axe"));
            await service.StopAsync(CancellationToken.None);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Data_refresh_survives_an_opendota_timeout()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var openDota = new FakeOpenDota(_ => throw new TaskCanceledException("timed out", new TimeoutException()));
        var repo = new DotaDataRepository();
        var path = TempFile("dota-data.json");
        var cache = new DotaDataCache(path);
        var updater = new DotaDataUpdater(Client(openDota, time), repo, cache, time, NullLogger<DotaDataUpdater>.Instance);
        var service = new DotaDataRefreshService(cache, repo, updater, new OpenDotaOptions(), time, NullLogger<DotaDataRefreshService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await RunUntil(time, () => openDota.Requests.Count >= 2, TimeSpan.FromMinutes(5));

        // It tried again after the failure instead of stopping.
        Assert.False(service.ExecuteTask!.IsCompleted);
        Assert.False(repo.IsLoaded);
        await service.StopAsync(CancellationToken.None);
    }

    // ---- On/off switches (Settings tab): a loop that is off idles, and starts working as soon as it's back on ----

    /// <summary>Moves the fake clock in steps without expecting anything to happen.</summary>
    private static async Task Idle(FakeTimeProvider time, TimeSpan step, int steps)
    {
        for (var i = 0; i < steps; i++)
        {
            time.Advance(step);
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Review_service_idles_while_reviews_are_off_and_resumes_when_turned_on()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var parsed = UnparsedMatch.Replace("\"match_id\":42,", "\"match_id\":42,\"version\":21,");
        var openDota = new FakeOpenDota(_ => Json(parsed));
        var switches = new FeatureSwitches();
        switches.Set(Feature.Reviews, false);
        var (service, path) = ReviewService(openDota, time, new FakeCoach(), PostGame(42), switches);
        try
        {
            await service.StartAsync(CancellationToken.None);
            // 15 minutes on the post-game screen with reviews off: nothing queued, OpenDota never asked.
            await Idle(time, TimeSpan.FromSeconds(15), 60);
            Assert.Empty(openDota.Requests);
            Assert.Empty(service.Pending);
            Assert.False(service.ExecuteTask!.IsCompleted);

            switches.Set(Feature.Reviews, true);
            await RunUntil(time, () => File.Exists(path) && service.Pending.Count == 0, TimeSpan.FromSeconds(15));
            Assert.NotEmpty(openDota.Requests);
            await service.StopAsync(CancellationToken.None);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Hero_pool_service_idles_while_off_and_fetches_once_turned_on()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var openDota = new FakeOpenDota(_ => Json("""[{"hero_id":104,"games":40,"win":24,"last_played":1765900000}]"""));
        var switches = new FeatureSwitches();
        switches.Set(Feature.HeroPool, false);
        var pool = new HeroPool(TempFile("pool.json"));
        var service = new HeroPoolService(pool, Client(openDota, time), Repo(), new GameStateStore(),
            new DraftOptions { SteamId = "39734277" }, time, NullLogger<HeroPoolService>.Instance, switches);
        try
        {
            await service.StartAsync(CancellationToken.None);
            await Idle(time, TimeSpan.FromMinutes(1), 10);
            Assert.Empty(openDota.Requests);
            Assert.Null(pool.Current);

            switches.Set(Feature.HeroPool, true);
            await RunUntil(time, () => pool.Current is not null, TimeSpan.FromMinutes(1));
            Assert.Equal(40, pool.Current!.TotalGames);
            await service.StopAsync(CancellationToken.None);
        }
        finally { File.Delete(pool.Path); }
    }

    [Fact]
    public async Task Live_tips_stop_while_off_and_come_back_when_turned_on()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var switches = new FeatureSwitches();
        switches.Set(Feature.LiveTips, false);
        var repo = Repo();
        var game = new GameStateStore();
        var feed = new LiveTipFeed();
        var coach = new FakeCoach { Answer = (_, _) => "Buy it now." };
        var service = new LiveCoachService(new LiveCoach(coach, new CoachOptions(), feed, time), new CoachOptions(), game,
            new CurrentDraft(), new EnemyItemLog(), new ItemSuggester(repo), repo, time,
            NullLogger<LiveCoachService>.Instance, switches);

        // A running match with lots of gold: an affordable-item tip is due at once. The state is sent again every
        // step, as Dota does, so it never counts as stale.
        void SendState() => game.Update(new GameState
        {
            Map = new MapState { Matchid = "7", GameState = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", ClockTime = 900 },
            Player = new PlayerState { Gold = 20000 },
            Hero = new HeroState { Name = "npc_dota_hero_legion_commander", Level = 12 },
        }, "{}", time.GetUtcNow());

        await service.StartAsync(CancellationToken.None);
        for (var i = 0; i < 30; i++)
        {
            SendState();
            time.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(10);
        }
        Assert.Empty(feed.All);
        Assert.Empty(coach.Calls);
        Assert.False(service.ExecuteTask!.IsCompleted);

        switches.Set(Feature.LiveTips, true);
        for (var i = 0; i < 200 && feed.All.Count == 0; i++)
        {
            SendState();
            time.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(10);
        }
        Assert.NotEmpty(feed.All);
        await service.StopAsync(CancellationToken.None);
    }
}
