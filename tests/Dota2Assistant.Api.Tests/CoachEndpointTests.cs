using System.Net;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Draft;

namespace Dota2Assistant.Api.Tests;

public class CoachEndpointTests
{
    [Fact]
    public async Task Status_names_the_provider_and_models()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/coach/status")).Json();

        Assert.Equal("Fake", body.GetProperty("provider").GetString());
        Assert.Equal("fake-fast", body.GetProperty("model").GetString());
        Assert.Equal("fake-smart", body.GetProperty("plan_model").GetString());
    }

    [Fact]
    public async Task A_coach_that_isnt_set_up_says_how_to_set_it_up()
    {
        using var app = new TestApp(coachConfigured: false);

        using var response = await app.CreateClient().PostObject("/coach/ask", new { question = "What now?" });
        var body = await response.Json();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Set up the fake coach.", body.GetProperty("detail").GetString());
        Assert.Empty(app.Coach.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_question_is_refused(string question)
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/ask", new { question });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Long_question_is_refused()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/ask", new { question = new string('a', 301) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Question_is_answered_from_the_live_game_and_cached()
    {
        using var app = new TestApp();
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi());

        var first = await (await http.PostObject("/coach/ask", new { question = "What should I buy?" })).Json();
        var second = await (await http.PostObject("/coach/ask", new { question = "What should I buy?" })).Json();

        Assert.Equal("A fine answer.", first.GetProperty("text").GetString());
        Assert.False(first.GetProperty("cached").GetBoolean());
        Assert.True(second.GetProperty("cached").GetBoolean());
        Assert.Single(app.Coach.Calls);
        Assert.Contains("I'm playing Legion Commander, level 11", app.Coach.LastPrompt);
        Assert.Contains("What should I buy?", app.Coach.LastPrompt);
    }

    [Fact]
    public async Task Question_without_a_game_is_answered_in_general_terms()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/ask", new { question = "How do I stack camps?" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Answer in general terms", app.Coach.LastPrompt);
    }

    [Fact]
    public async Task Network_failure_becomes_a_readable_error_and_is_not_cached()
    {
        using var app = new TestApp();
        app.Coach.Error = new HttpRequestException("Ollama is not reachable");
        var http = app.CreateClient();

        using var failed = await http.PostObject("/coach/ask", new { question = "Hi?" });
        app.Coach.Error = null;
        using var retried = await http.PostObject("/coach/ask", new { question = "Hi?" });

        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Contains("Ollama is not reachable", (await failed.Json()).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    [Fact]
    public async Task Any_model_error_becomes_a_readable_error_not_a_500()
    {
        using var app = new TestApp();
        app.Coach.Error = new InvalidOperationException("The model sent something odd.");

        using var response = await app.CreateClient().PostObject("/coach/ask", new { question = "Hi?" });

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("something odd", (await response.Json()).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Draft_explanation_needs_an_enemy()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/draft", new { enemies = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Draft_explanation_names_the_suggested_heroes()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/draft", new { enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Legion Commander", app.Coach.LastPrompt);
    }

    [Fact]
    public async Task Game_plan_needs_a_hero_and_an_enemy()
    {
        using var app = new TestApp();
        var http = app.CreateClient();

        using var noHero = await http.PostJson("/coach/plan", "{}");
        using var noEnemy = await http.PostObject("/coach/plan", new { hero = "Legion Commander" });

        Assert.Equal(HttpStatusCode.BadRequest, noHero.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noEnemy.StatusCode);
    }

    [Fact]
    public async Task Game_plan_uses_the_ability_texts_and_the_stronger_model()
    {
        using var app = new TestApp();
        app.Coach.Answer = (_, _) => "Lane: play safe.\nPower spikes: level 6 Duel.\nWhen to fight: after Blink.\nFocus: Riki.\nWatch out: Lion.";
        app.Get<CurrentDraft>().Set(new DraftState { Enemies = ["Riki", "Lion"] });
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi(phase: "DOTA_GAMERULES_STATE_STRATEGY_TIME"));

        var body = await (await http.PostJson("/coach/plan", "{}")).Json();

        var sections = body.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("label").GetString()).ToList();
        Assert.Equal(["Lane", "Power spikes", "When to fight", "Focus", "Watch out"], sections);
        Assert.Equal("fake-smart", app.Coach.Calls[^1].Call!.Model);
        Assert.Contains("Duel: Legion Commander and the target enemy hero are forced to attack", app.Coach.LastPrompt);
        Assert.Contains("ultimate: Finger of Death", app.Coach.LastPrompt);
    }

    [Fact]
    public async Task Game_plan_for_an_unknown_hero_is_not_found()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/plan", new { hero = "Nobody", enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Smart_items_answer_later_without_making_the_overlay_wait()
    {
        using var app = new TestApp();
        app.Coach.Gate = new TaskCompletionSource();
        app.Coach.Answer = (_, _) => "Black King Bar: blocks Lion's disables.\nSomething Made Up: no.\nBoots of Travel: map control.";
        var http = app.CreateClient();
        await http.Gsi(TestData.Gsi());

        using var pending = await http.GetAsync("/coach/items/smart");
        app.Coach.Gate.SetResult();
        await Task.Delay(50);
        var ready = await (await http.GetAsync("/coach/items/smart")).Json();

        Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);
        var names = ready.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();
        Assert.Equal(["Black King Bar", "Boots of Travel"], names);
        Assert.True(ready.GetProperty("items")[0].GetProperty("can_afford").GetBoolean());
    }

    [Fact]
    public async Task Smart_items_need_a_hero()
    {
        using var app = new TestApp();

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/coach/items/smart")).StatusCode);
    }

    [Fact]
    public async Task Item_explanation_needs_a_hero()
    {
        using var app = new TestApp();

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/coach/items")).StatusCode);
    }

    [Fact]
    public async Task Why_pick_explains_one_hero_against_the_enemies()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/why/pick", new { hero = "Legion Commander", enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Riki", app.Coach.LastPrompt);
        Assert.Equal(CoachPrompts.WhySystem, app.Coach.Calls[^1].System);
    }

    [Fact]
    public async Task Why_pick_for_an_unknown_hero_is_not_found()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/why/pick", new { hero = "Nobody", enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Why_pick_needs_an_enemy()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/why/pick", new { hero = "Axe", enemies = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Why_item_works_for_an_item_outside_the_suggestions()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/why/item", new { item = "item_ghost", hero = "Axe", enemies = new[] { "Riki" } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Ghost Scepter", app.Coach.LastPrompt);
    }

    [Fact]
    public async Task Why_item_for_an_unknown_item_is_not_found()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostObject("/coach/why/item", new { item = "made_up", hero = "Axe" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Tips_feed_shows_the_tips_and_roshan_kills()
    {
        using var app = new TestApp();
        app.Get<LiveTipFeed>().Add(new LiveTip(DateTimeOffset.UtcNow, 610, TipKind.Detection, "Carry Dust.", false));

        var body = await (await app.CreateClient().GetAsync("/coach/tips")).Json();

        var tip = Assert.Single(body.GetProperty("tips").EnumerateArray());
        Assert.Equal("10:10", tip.GetProperty("clock").GetString());
        Assert.Equal("Carry Dust.", tip.GetProperty("text").GetString());
        Assert.Equal(0, body.GetProperty("roshan_kills").GetArrayLength());
    }

    [Fact]
    public async Task Hero_pool_summary_needs_a_pool()
    {
        using var app = new TestApp();

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().PostJson("/coach/profile", "{}")).StatusCode);
    }

    [Fact]
    public async Task Review_needs_a_match_id()
    {
        using var app = new TestApp();

        using var response = await app.CreateClient().PostJson("/coach/review", "{}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Reviews_list_is_empty_at_first()
    {
        using var app = new TestApp();

        var body = await (await app.CreateClient().GetAsync("/coach/reviews")).Json();

        Assert.Equal(0, body.GetProperty("reviews").GetArrayLength());
        Assert.Equal(0, body.GetProperty("pending").GetArrayLength());
    }
}
