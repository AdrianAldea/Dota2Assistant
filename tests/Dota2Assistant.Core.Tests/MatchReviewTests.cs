using System.Net;
using System.Text;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.OpenDota;

namespace Dota2Assistant.Core.Tests;

public class MatchReviewTests
{
    private const long MatchId = 8123456789;
    private const string MySteamId = "76561198000000005"; // account id 39734277

    private static DotaDataRepository Repo()
    {
        var repo = new DotaDataRepository();
        repo.Replace(new DotaData
        {
            Heroes =
            [
                new Hero { Id = 2, Name = "npc_dota_hero_axe", LocalizedName = "Axe" },
                new Hero { Id = 26, Name = "npc_dota_hero_lion", LocalizedName = "Lion" },
                new Hero { Id = 11, Name = "npc_dota_hero_nevermore", LocalizedName = "Shadow Fiend" },
            ],
            Items =
            [
                new Item { Id = 1, Key = "blink", DisplayName = "Blink Dagger", Cost = 2250 },
                new Item { Id = 2, Key = "magic_wand", DisplayName = "Magic Wand", Cost = 450 },
            ],
        });
        return repo;
    }

    // A parsed match: I'm Axe on Radiant (account 39734277), Radiant lost.
    private const string ParsedMatch = """
        {"match_id":8123456789,"duration":2460,"radiant_win":false,"start_time":1765800000,"version":21,
         "players":[
          {"account_id":39734277,"hero_id":2,"isRadiant":true,"kills":4,"deaths":9,"assists":7,"last_hits":120,"denies":3,
           "gold_per_min":380,"xp_per_min":450,"level":19,"net_worth":11000,"hero_damage":18000,"tower_damage":900,"hero_healing":0,
           "lane_role":3,"lh_t":[0,4,8,12,16,20,24,28,31,35,38,42],"life_state_dead":420,
           "purchase_log":[{"time":-80,"key":"magic_wand"},{"time":840,"key":"blink"},{"time":900,"key":"blink"}],
           "killed_by":{"npc_dota_hero_lion":5,"npc_dota_hero_nevermore":3},
           "obs_placed":1,"sen_placed":0,"benchmarks":{"gold_per_min":{"raw":380,"pct":0.21}}},
          {"account_id":null,"hero_id":26,"isRadiant":false,"kills":10,"deaths":2,"assists":12},
          {"account_id":null,"hero_id":11,"isRadiant":false,"kills":15,"deaths":3,"assists":5}
         ]}
        """;

    [Fact]
    public void Facts_include_stats_deaths_items_and_benchmarks()
    {
        var match = System.Text.Json.JsonSerializer.Deserialize<OdMatch>(ParsedMatch, OpenDotaClient.Json)!;

        var facts = new MatchFactsBuilder(Repo()).Build(match, new ReviewTarget(MatchId, MySteamId, null))!;

        Assert.Equal("Axe", facts.Hero);
        Assert.False(facts.Won);
        Assert.True(facts.Parsed);
        var text = string.Join("\n", facts.Lines);
        Assert.Contains("Result: lost after 41:00", text);
        Assert.Contains("K/D/A: 4/9/7", text);
        Assert.Contains("Lane: off lane.", text);
        Assert.Contains("Last hits at 10 minutes: 38.", text);
        Assert.Contains("Time spent dead: 7:00 (17% of the game)", text);
        Assert.Contains("Killed by: Lion 5x, Shadow Fiend 3x.", text);
        Assert.Contains("Big item timings: Blink Dagger 14:00.", text);
        Assert.Contains("gold per min better than 21%", text);
        Assert.Contains("Enemies: Lion, Shadow Fiend.", text);
    }

    [Fact]
    public void Player_is_found_by_hero_when_the_account_is_hidden()
    {
        var match = System.Text.Json.JsonSerializer.Deserialize<OdMatch>(ParsedMatch, OpenDotaClient.Json)!;
        var builder = new MatchFactsBuilder(Repo());

        Assert.Equal("Lion", builder.Build(match, new ReviewTarget(MatchId, "123", "npc_dota_hero_lion"))!.Hero);
        Assert.Null(builder.Build(match, new ReviewTarget(MatchId, "123", null)));
    }

    [Fact]
    public void Review_prompt_has_the_facts_and_earlier_reviews()
    {
        var facts = new MatchFacts(MatchId, "Axe", false, 2460, true, ["K/D/A: 4/9/7."]);
        var earlier = new[]
        {
            new MatchReviewRecord { MatchId = 1, Hero = "Lion", Won = true, Text = "Problem: died alone. Fix: farm with the team.\nHabit: dying alone" },
            new MatchReviewRecord { MatchId = MatchId, Hero = "Axe", Text = "the same match, reviewed before" },
        };

        var prompt = CoachPrompts.ForReview(facts, earlier);

        Assert.Contains("- K/D/A: 4/9/7.", prompt);
        Assert.Contains("- Lion, won: Problem: died alone. Fix: farm with the team. | Habit: dying alone", prompt);
        Assert.DoesNotContain("the same match", prompt);
    }

    [Fact]
    public async Task Store_keeps_newest_first_and_replaces_the_same_match()
    {
        var path = Path.Combine(Path.GetTempPath(), $"reviews-{Guid.NewGuid():N}.json");
        try
        {
            var store = new ReviewStore(path);
            await store.SaveAsync(new MatchReviewRecord { MatchId = 1, Text = "first" }, CancellationToken.None);
            await store.SaveAsync(new MatchReviewRecord { MatchId = 2, Text = "second" }, CancellationToken.None);
            await store.SaveAsync(new MatchReviewRecord { MatchId = 1, Text = "first again" }, CancellationToken.None);

            var all = await new ReviewStore(path).LoadAsync(CancellationToken.None);

            Assert.Equal([1L, 2L], all.Select(r => r.MatchId));
            Assert.Equal("first again", all[0].Text);
        }
        finally { File.Delete(path); }
    }

    // ---- MatchReviewer with a fake OpenDota and a fake model ----

    private sealed class FakeOpenDota(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FakeLlm : ICoachLlm
    {
        public string? Prompt { get; private set; }
        public string Provider => "Fake";
        public bool IsConfigured => true;
        public string SetupHint => "";
        public LlmCall Fast => new("fast", 100, null);
        public LlmCall Smart => new("smart", 100, null);
        public Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
        {
            Prompt = prompt;
            return Task.FromResult("Intro line\n\nProblem: died to Lion 5 times. Fix: buy Black King Bar.");
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (MatchReviewer Reviewer, FakeOpenDota OpenDota, ReviewStore Store, string Path) Reviewer(string matchJson, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new FakeOpenDota(r => r.Method == HttpMethod.Post ? Json(HttpStatusCode.OK, "{}") : Json(status, matchJson));
        var options = new OpenDotaOptions { MinRequestInterval = TimeSpan.Zero };
        var client = new OpenDotaClient(new HttpClient(handler) { BaseAddress = new Uri(options.BaseUrl) }, options, TimeProvider.System);
        var path = Path.Combine(Path.GetTempPath(), $"reviews-{Guid.NewGuid():N}.json");
        var store = new ReviewStore(path);
        return (new MatchReviewer(client, new MatchFactsBuilder(Repo()), store, new FakeLlm(), TimeProvider.System), handler, store, path);
    }

    [Fact]
    public async Task Reviewer_writes_and_saves_a_review()
    {
        var (reviewer, _, store, path) = Reviewer(ParsedMatch);
        try
        {
            var result = await reviewer.ReviewAsync(new ReviewTarget(MatchId, MySteamId, null), acceptUnparsed: false, CancellationToken.None);

            Assert.Equal(ReviewStatus.Done, result.Status);
            Assert.Equal("smart", result.Review!.Model);
            Assert.StartsWith("Intro line\nProblem:", result.Review.Text);
            Assert.Single(await store.LoadAsync(CancellationToken.None));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Missing_match_means_try_later()
    {
        var (reviewer, _, _, _) = Reviewer("""{"error":"Not Found"}""", HttpStatusCode.NotFound);

        var result = await reviewer.ReviewAsync(new ReviewTarget(MatchId, MySteamId, null), acceptUnparsed: true, CancellationToken.None);

        Assert.Equal(ReviewStatus.NotOnOpenDota, result.Status);
    }

    [Fact]
    public async Task Unparsed_match_asks_for_a_parse_unless_basic_stats_are_accepted()
    {
        var unparsed = ParsedMatch.Replace("\"version\":21,", "");
        var (reviewer, openDota, _, path) = Reviewer(unparsed);
        try
        {
            var waiting = await reviewer.ReviewAsync(new ReviewTarget(MatchId, MySteamId, null), acceptUnparsed: false, CancellationToken.None);
            var basic = await reviewer.ReviewAsync(new ReviewTarget(MatchId, MySteamId, null), acceptUnparsed: true, CancellationToken.None);

            Assert.Equal(ReviewStatus.WaitingForParse, waiting.Status);
            Assert.Contains($"POST /api/request/{MatchId}", openDota.Requests);
            Assert.Equal(ReviewStatus.Done, basic.Status);
            Assert.False(basic.Review!.Parsed);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task A_parse_already_requested_is_not_requested_again()
    {
        var unparsed = ParsedMatch.Replace("\"version\":21,", "");
        var (reviewer, openDota, _, path) = Reviewer(unparsed);
        try
        {
            var result = await reviewer.ReviewAsync(new ReviewTarget(MatchId, MySteamId, null), acceptUnparsed: false,
                CancellationToken.None, requestParse: false);

            Assert.Equal(ReviewStatus.WaitingForParse, result.Status);
            Assert.DoesNotContain(openDota.Requests, r => r.StartsWith("POST", StringComparison.Ordinal));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Player_not_in_the_match_is_reported()
    {
        var (reviewer, _, _, path) = Reviewer(ParsedMatch);
        try
        {
            var result = await reviewer.ReviewAsync(new ReviewTarget(MatchId, "76561197960265729", null), acceptUnparsed: true, CancellationToken.None);

            Assert.Equal(ReviewStatus.PlayerNotFound, result.Status);
        }
        finally { File.Delete(path); }
    }
}
