using System.Net;
using Dota2Assistant.Api.Endpoints;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Api.Tests;

public class GsiEndpointTests
{
    [Fact]
    public async Task Health_answers()
    {
        using var app = new TestApp();
        var body = await (await app.CreateClient().GetAsync("/health")).Json();

        Assert.Equal("running", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Game_state_with_the_right_token_is_stored()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        await http.Gsi(TestData.Gsi());
        var state = await (await http.GetAsync("/state")).Json();

        Assert.Equal("npc_dota_hero_legion_commander", state.GetProperty("state").GetProperty("hero").GetProperty("name").GetString());
        Assert.False(state.GetProperty("state").TryGetProperty("auth", out _));
        Assert.True(state.GetProperty("age_seconds").GetInt32() < 5);
    }

    [Fact]
    public async Task Wrong_token_is_rejected()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        using var response = await http.PostJson("/gsi", TestData.Gsi(token: "guess"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/state")).StatusCode);
    }

    [Fact]
    public async Task Missing_token_is_rejected()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostJson("/gsi", """{"map":{"matchid":"1"}}""");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task Bad_payload_is_a_bad_request(string body)
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostJson("/gsi", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task State_before_any_game_is_not_found()
    {
        using var app = new TestApp();

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/state")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/state/raw")).StatusCode);
    }

    [Fact]
    public async Task Raw_state_never_shows_the_token()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi());

        var raw = await (await http.GetAsync("/state/raw")).Content.ReadAsStringAsync();

        Assert.DoesNotContain(TestApp.Token, raw);
        Assert.Contains("legion_commander_duel", raw);
    }

    [Theory]
    [InlineData("""{"auth":{"token":"x"},"map":{"matchid":"1"}}""", false)]
    [InlineData("""{"map":{"matchid":"1"}}""", false)]
    public void Auth_is_removed_from_raw_json(string json, bool hasAuth)
    {
        var clean = GsiEndpoints.WithoutAuth(json);

        Assert.Equal(hasAuth, clean.Contains("auth"));
        Assert.Contains("matchid", clean);
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    public void Raw_text_that_isnt_an_object_is_returned_as_is(string text) =>
        Assert.Equal(text, GsiEndpoints.WithoutAuth(text));

    [Fact]
    public async Task A_new_match_clears_the_draft_and_the_enemy_items()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi(matchId: "1"));
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = ["Riki"] });
        app.Get<EnemyItemLog>().Record("1", new EnemyItemReading(TestData.Riki, ["blink"]), 600);

        await http.Gsi(TestData.Gsi(matchId: "2"));

        Assert.Empty(app.Get<CurrentDraft>().State.Enemies);
        Assert.Equal("new-match", app.Get<CurrentDraft>().State.Source);
        Assert.Empty(app.Get<EnemyItemLog>().All);
    }

    [Fact]
    public async Task The_first_match_seen_keeps_the_draft()
    {
        using var app = new TestApp();
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = ["Riki"] });

        await app.CreateClient().Gsi(TestData.Gsi(matchId: "1"));

        Assert.Equal(["Riki"], app.Get<CurrentDraft>().State.Enemies);
    }
}
