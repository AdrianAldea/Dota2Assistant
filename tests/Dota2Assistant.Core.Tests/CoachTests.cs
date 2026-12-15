using System.Net;
using System.Text;
using System.Text.Json;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Items;

namespace Dota2Assistant.Core.Tests;

public class CoachTests
{
    private sealed class FakeHandler(HttpStatusCode status, string response) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    private static (ClaudeClient Client, FakeHandler Handler) Client(HttpStatusCode status, string response, string? key = "sk-test")
    {
        var handler = new FakeHandler(status, response);
        var options = new ClaudeOptions { ApiKey = key, Model = "claude-haiku-5-5" };
        return (new ClaudeClient(new HttpClient(handler) { BaseAddress = new Uri(options.BaseUrl) }, options), handler);
    }

    [Fact]
    public async Task Sends_a_messages_request_and_reads_the_text()
    {
        var (client, handler) = Client(HttpStatusCode.OK,
            """{"id":"msg_1","type":"message","role":"assistant","content":[{"type":"text","text":" Pick Axe. "}],"stop_reason":"end_turn"}""");

        var text = await client.AskAsync("system prompt", "user prompt", CancellationToken.None);

        Assert.Equal("Pick Axe.", text);
        Assert.Equal("https://api.anthropic.com/v1/messages", handler.Request!.RequestUri!.ToString());
        Assert.Equal("sk-test", handler.Request.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", handler.Request.Headers.GetValues("anthropic-version").Single());

        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("claude-haiku-5-5", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(1500, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal("low", body.RootElement.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("system prompt", body.RootElement.GetProperty("system").GetString());
        Assert.Equal("user", body.RootElement.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task Api_errors_become_http_request_exceptions()
    {
        var (client, _) = Client(HttpStatusCode.TooManyRequests, """{"type":"error","error":{"type":"rate_limit_error"}}""");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.AskAsync("s", "p", CancellationToken.None));

        Assert.Contains("429", ex.Message);
    }

    [Fact]
    public async Task Smart_call_uses_the_plan_model_and_skips_thinking_blocks()
    {
        var (client, handler) = Client(HttpStatusCode.OK,
            """{"content":[{"type":"thinking","thinking":""},{"type":"text","text":"Lane: stay safe."}],"stop_reason":"end_turn"}""");

        var text = await client.AskAsync("s", "p", CancellationToken.None, client.Smart);

        Assert.Equal("Lane: stay safe.", text);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("claude-sonnet-5-5", body.RootElement.GetProperty("model").GetString());
        Assert.Equal("medium", body.RootElement.GetProperty("output_config").GetProperty("effort").GetString());
    }

    [Fact]
    public async Task Refusals_become_http_request_exceptions()
    {
        var (client, _) = Client(HttpStatusCode.OK, """{"content":[],"stop_reason":"refusal"}""");

        await Assert.ThrowsAsync<HttpRequestException>(() => client.AskAsync("s", "p", CancellationToken.None));
    }

    [Fact]
    public void Not_configured_without_a_key() =>
        Assert.False(Client(HttpStatusCode.OK, "{}", key: null).Client.IsConfigured);

    [Fact]
    public void Draft_prompt_contains_the_calculated_numbers()
    {
        var axe = new HeroRef(2, "npc_dota_hero_axe", "Axe");
        var suggestion = new DraftSuggestion(
            Enemies: [new HeroRef(1, "npc_dota_hero_antimage", "Anti-Mage")],
            Allies: [],
            UnknownHeroes: [],
            Picks: [new PickCandidate(axe, 0.123, 0.1, 0.023, true, [new EnemyMatchup("Anti-Mage", 293, 0.59, 0.09)], "")]);

        var prompt = CoachPrompts.ForDraft(suggestion);

        Assert.Contains("Enemy heroes: Anti-Mage", prompt);
        Assert.Contains("My team: none yet", prompt);
        Assert.Contains("Axe: score +12.3%, one of my comfort heroes", prompt);
        Assert.Contains("vs Anti-Mage: advantage +9.0% over 293 games", prompt);
    }

    [Fact]
    public void Item_prompt_lists_threats_and_affordable_items()
    {
        var suggestion = new ItemSuggestions("Axe", GameStage.Mid, 2600,
            [new EnemyThreatInfo("Riki", ["invisible"])],
            [new ItemSuggestion("dust", "Dust of Appearance", 80, 80, true, 0.3, ["vs Riki (invisible)"])]);

        var prompt = CoachPrompts.ForItems(suggestion);

        Assert.Contains("I'm playing Axe. Game stage: Mid. I have 2600 gold.", prompt);
        Assert.Contains("- Riki: invisible", prompt);
        Assert.Contains("Dust of Appearance: 80 gold left (can buy now); vs Riki (invisible)", prompt);
    }
}
