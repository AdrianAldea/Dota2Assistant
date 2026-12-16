using System.Net;
using System.Text;
using System.Text.Json;
using Dota2Assistant.Core.Coach;

namespace Dota2Assistant.Core.Tests;

public class OllamaClientTests
{
    // Records the request and answers with a fixed response, so no Ollama server is needed.
    private sealed class FakeHandler(HttpStatusCode status, string response, bool fail = false) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (fail) throw new HttpRequestException("Connection refused");
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    private static (OllamaClient Client, FakeHandler Handler) Client(HttpStatusCode status, string response, bool fail = false)
    {
        var handler = new FakeHandler(status, response, fail);
        var options = new OllamaOptions();
        return (new OllamaClient(new HttpClient(handler) { BaseAddress = new Uri(options.BaseUrl) }, options), handler);
    }

    [Fact]
    public async Task Sends_a_chat_request_and_reads_the_answer()
    {
        var (client, handler) = Client(HttpStatusCode.OK,
            """{"model":"qwen3:8b","message":{"role":"assistant","content":" Buy Dust. "},"done":true,"done_reason":"stop"}""");

        var text = await client.AskAsync("system prompt", "user prompt", CancellationToken.None);

        Assert.Equal("Buy Dust.", text);
        Assert.Equal("http://localhost:11434/api/chat", handler.Request!.RequestUri!.ToString());

        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("qwen3:8b", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.False(root.GetProperty("think").GetBoolean());
        Assert.Equal(400, root.GetProperty("options").GetProperty("num_predict").GetInt32());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("user prompt", root.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Missing_model_says_how_to_download_it()
    {
        var (client, _) = Client(HttpStatusCode.NotFound, """{"error":"model \"qwen3:8b\" not found, try pulling it first"}""");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.AskAsync("s", "p", CancellationToken.None));

        Assert.Contains("ollama pull qwen3:8b", ex.Message);
    }

    [Fact]
    public async Task Ollama_not_running_says_to_start_it()
    {
        var (client, _) = Client(HttpStatusCode.OK, "", fail: true);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.AskAsync("s", "p", CancellationToken.None));

        Assert.Contains("Start Ollama", ex.Message);
    }

    [Fact]
    public void Plan_uses_the_quick_model_when_no_plan_model_is_set() =>
        Assert.Equal("qwen3:8b", Client(HttpStatusCode.OK, "{}").Client.Smart.Model);

    [Theory]
    [InlineData("<think>hmm</think>\nPick Axe.", "Pick Axe.")]
    [InlineData("<think>never closed", "")]
    [InlineData("Pick Axe.", "Pick Axe.")]
    public void Inline_thinking_is_removed(string raw, string expected) =>
        Assert.Equal(expected, OllamaClient.CleanAnswer(raw));
}
