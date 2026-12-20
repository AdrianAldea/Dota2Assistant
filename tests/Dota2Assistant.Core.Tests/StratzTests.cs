using System.Net;
using System.Text;
using System.Text.Json;
using Dota2Assistant.Core.Knowledge;
using Dota2Assistant.Core.Stratz;

namespace Dota2Assistant.Core.Tests;

public class StratzTests
{
    // Answers each request from a list, in order, and records what was sent. No network needed.
    private sealed class FakeHandler(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        private int _next;
        public List<(HttpRequestMessage Request, string Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add((request, await request.Content!.ReadAsStringAsync(ct)));
            var (status, body) = answers[Math.Min(_next++, answers.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static StratzClient Client(FakeHandler handler, int perRequest = 8) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.stratz.com/") },
            new StratzOptions { Token = " secret ", HeroesPerRequest = perRequest, RequestInterval = TimeSpan.Zero });

    // What STRATZ answers for heroes 1 and 2 (aliases m1/l1, m2/l2).
    private const string TwoHeroes = """
        {"data":{"heroStats":{
          "m1":[{"heroId":1,"vs":[{"heroId2":2,"matchCount":500,"winCount":300},{"heroId2":3,"matchCount":400,"winCount":160}]}],
          "l1":[{"heroId2":2,"matchCount":200,"winCount":120,"drawCount":30,"lossCount":50}],
          "m2":[{"heroId":2,"vs":[{"heroId2":1,"matchCount":500,"winCount":200}]}],
          "l2":[]
        }}}
        """;

    [Fact]
    public async Task Asks_several_heroes_in_one_request_and_reads_each_alias()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, TwoHeroes));

        var stats = await Client(handler).GetHeroStatsAsync([1, 2], "LEGEND_ANCIENT", CancellationToken.None);

        Assert.Single(handler.Sent);
        var (request, body) = handler.Sent[0];
        Assert.Equal("https://api.stratz.com/graphql", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("secret", request.Headers.Authorization.Parameter);
        Assert.Equal("STRATZ_API", request.Headers.UserAgent.ToString());

        var query = JsonDocument.Parse(body).RootElement.GetProperty("query").GetString()!;
        Assert.Contains("m1: matchUp(heroId: 1", query);
        Assert.Contains("l2: laneOutcome(heroId: 2, isWith: false", query);
        Assert.Contains("bracketBasicIds: [LEGEND_ANCIENT]", query);

        Assert.Equal([1, 2], stats.Select(s => s.HeroId));
        Assert.Equal(new StratzVs(3, 400, 160), stats[0].Vs[1]);
        Assert.Equal(new StratzLane(2, 200, 120, 30, 50), stats[0].Lanes[0]);
        Assert.Empty(stats[1].Lanes);
    }

    [Fact]
    public async Task Splits_the_heroes_into_batches()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, """{"data":{"heroStats":{}}}"""));
        var progress = new List<(int, int)>();

        var stats = await Client(handler, perRequest: 2).GetHeroStatsAsync([1, 2, 3, 4, 5], null, CancellationToken.None,
            new SyncProgress<(int, int)>(progress.Add));

        Assert.Equal(3, handler.Sent.Count);
        Assert.Equal(5, stats.Count);
        Assert.Equal([(2, 5), (4, 5), (5, 5)], progress);
        // No bracket = all games: the argument is left out.
        Assert.DoesNotContain("bracketBasicIds", handler.Sent[0].Body);
    }

    [Fact]
    public void An_unknown_bracket_never_reaches_the_query()
    {
        var query = StratzClient.BuildQuery([1], "LEGEND_ANCIENT]) { x } #");
        Assert.DoesNotContain("bracketBasicIds", query);
        Assert.Null(new StratzOptions { Bracket = "mythic" }.BracketOrNull);
        Assert.Equal("DIVINE_IMMORTAL", new StratzOptions { Bracket = " divine_immortal " }.BracketOrNull);
    }

    [Fact]
    public async Task GraphQL_errors_and_a_bad_token_become_readable_messages()
    {
        var errors = new FakeHandler((HttpStatusCode.OK, """{"errors":[{"message":"Unknown field matchUp"}],"data":null}"""));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Client(errors).GetHeroStatsAsync([1], null, CancellationToken.None));
        Assert.Contains("Unknown field matchUp", ex.Message);

        var refused = new FakeHandler((HttpStatusCode.Forbidden, "{}"));
        ex = await Assert.ThrowsAsync<HttpRequestException>(() => Client(refused).GetHeroStatsAsync([1], null, CancellationToken.None));
        Assert.Contains("token", ex.Message);
        Assert.DoesNotContain("secret", ex.Message);
    }

    [Fact]
    public async Task Needs_a_token()
    {
        var client = new StratzClient(new HttpClient(), new StratzOptions());
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetHeroStatsAsync([1], null, CancellationToken.None));
    }

    // ---- From numbers to notes ----

    private static readonly Dictionary<int, string> Names = new() { [1] = "Anti-Mage", [2] = "Axe", [3] = "Bane", [4] = "Bloodseeker" };

    [Fact]
    public void Writes_a_matchup_note_and_a_lane_note_per_hero()
    {
        var stats = new StratzHeroStats(1,
            [new(2, 500, 300), new(3, 400, 160), new(4, 50, 50)],
            [new(2, 200, 120, 30, 50), new(3, 100, 20, 10, 70)]);

        var chunks = StratzChunker.Chunks([stats], "LEGEND_ANCIENT", Names.GetValueOrDefault).ToList();

        Assert.Equal(["stratz:LEGEND_ANCIENT:1:vs", "stratz:LEGEND_ANCIENT:1:lane"], chunks.Select(c => c.Id));
        Assert.All(chunks, c => Assert.Equal(1, c.HeroId));
        var vs = chunks[0].Text;
        // 460 wins of 900 games = 51.1%; against Axe 60% is +8.9 points.
        Assert.Contains("Anti-Mage wins 51.1% of games overall", vs);
        Assert.Contains("Axe 60.0% (+8.9 pts, 500 games)", vs);
        Assert.Contains("Legend–Ancient", vs);
        // Bloodseeker has only 50 games: too few to say anything.
        Assert.DoesNotContain("Bloodseeker", vs);

        var lane = chunks[1].Text;
        Assert.Contains("wins the lane most often against: Axe (won 60.0% of 200 lanes)", lane);
        Assert.Contains("loses the lane most often to: Bane (lost 70.0% of 100 lanes)", lane);
    }

    [Fact]
    public void Skips_heroes_without_a_name_or_enough_games()
    {
        var unknown = new StratzHeroStats(999, [new(2, 500, 300)], []);
        var tiny = new StratzHeroStats(2, [new(1, 10, 5)], [new(1, 10, 5, 0, 5)]);
        Assert.Empty(StratzChunker.Chunks([unknown, tiny], null, Names.GetValueOrDefault));
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
