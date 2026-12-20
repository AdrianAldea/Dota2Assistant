using System.Net;
using System.Text;
using System.Text.Json;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Eval;
using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Core.Tests;

public class EvalTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "d2a-eval-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // A coach that always answers the same, and counts the calls.
    private sealed class FixedCoach(string answer) : ICoachLlm
    {
        public int Calls { get; private set; }
        public string Provider => "Ollama";
        public bool IsConfigured => true;
        public string SetupHint => "";
        public LlmCall Fast => new("fast-model", 400, null);
        public LlmCall Smart => new("smart-model", 900, null);

        public Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
        {
            Calls++;
            return Task.FromResult(answer);
        }
    }

    // Answers /api/chat and /api/ps like Ollama, and keeps every chat request body.
    private sealed class FakeOllama(string chatJson, string psJson = """{"models":[]}""", HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<JsonElement> Chats { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/api/ps"))
                return Json(HttpStatusCode.OK, psJson);
            Chats.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.Clone());
            return Json(status, chatJson);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static OllamaBench Bench(FakeOllama fake) => new(new HttpClient(fake) { BaseAddress = new Uri("http://localhost:11434/") });

    private const string ChatAnswer =
        """{"message":{"role":"assistant","content":"<think>hmm</think> Buy a Black King Bar."},"load_duration":2000000000,"prompt_eval_count":300,"eval_count":50,"eval_duration":1000000000}""";

    private static EvalCase Case(string id, string feature = Feature.LiveTips, string answer = "old answer") => new()
    {
        Id = id, Feature = feature, System = "s", Prompt = "p", MaxTokens = 100,
        RecordedModel = "qwen3:8b", RecordedAnswer = answer, RecordedAt = DateTimeOffset.Parse("2026-12-20T17:00:00+02:00"),
    };

    [Fact]
    public async Task Recorder_saves_the_question_with_its_feature_when_the_switch_is_on()
    {
        var features = new FeatureSwitches();
        features.Set(Feature.RecordPrompts, true);
        var coach = new RecordingCoachLlm(new FixedCoach("Go Roshan now."), features, _folder);

        var answer = await coach.AskAsync(CoachPrompts.LiveSystem, "Roshan is down", CancellationToken.None);

        Assert.Equal("Go Roshan now.", answer);
        var saved = Assert.Single(EvalCaseFiles.Load(_folder));
        Assert.Equal(Feature.LiveTips, saved.Feature);
        Assert.Equal("Roshan is down", saved.Prompt);
        Assert.Equal("fast-model", saved.RecordedModel); // No call given = the fast model, like the real client.
        Assert.Equal(400, saved.MaxTokens);
        Assert.Equal("Go Roshan now.", saved.RecordedAnswer);
        Assert.StartsWith("live_tips-", saved.Id);
    }

    [Fact]
    public async Task Recorder_saves_nothing_when_the_switch_is_off()
    {
        var inner = new FixedCoach("ok");
        var coach = new RecordingCoachLlm(inner, new FeatureSwitches(defaults: new Dictionary<string, bool> { [Feature.RecordPrompts] = false }), _folder);

        await coach.AskAsync(CoachPrompts.PlanSystem, "plan", CancellationToken.None, coach.Smart);

        Assert.Equal(1, inner.Calls);
        Assert.False(Directory.Exists(_folder));
    }

    [Theory]
    [InlineData(nameof(CoachPrompts.LiveSystem), Feature.LiveTips)]
    [InlineData(nameof(CoachPrompts.PlanSystem), Feature.GamePlan)]
    [InlineData(nameof(CoachPrompts.ReviewSystem), Feature.Reviews)]
    [InlineData(nameof(CoachPrompts.WhySystem), Feature.Why)]
    [InlineData(nameof(CoachPrompts.AskSystem), Feature.Ask)]
    [InlineData(nameof(CoachPrompts.System), Feature.CoachExplain)]
    public void Every_coach_prompt_maps_to_its_feature(string field, string feature)
    {
        var system = (string)typeof(CoachPrompts).GetField(field)!.GetValue(null)!;
        Assert.Equal(feature, EvalCaseFiles.FeatureOf(system));
    }

    [Fact]
    public void Smart_items_and_hero_pool_prompts_map_too()
    {
        Assert.Equal(Feature.SmartItems, EvalCaseFiles.FeatureOf(SmartItems.System));
        Assert.Equal(Feature.HeroPool, EvalCaseFiles.FeatureOf(HeroPoolPrompts.System));
        Assert.Equal("other", EvalCaseFiles.FeatureOf("something else"));
    }

    [Fact]
    public void Saving_twice_in_the_same_moment_keeps_both_and_broken_files_are_skipped()
    {
        EvalCaseFiles.Save(_folder, Case("x"));
        EvalCaseFiles.Save(_folder, Case("x"));
        File.WriteAllText(Path.Combine(_folder, "broken.json"), "{ not json");
        var skipped = new List<string>();

        var cases = EvalCaseFiles.Load(_folder, (path, _) => skipped.Add(Path.GetFileName(path)));

        Assert.Equal(2, cases.Count);
        Assert.NotEqual(cases[0].Id, cases[1].Id);
        Assert.Equal(["broken.json"], skipped);
    }

    [Fact]
    public async Task Bench_measures_speed_and_gpu_share_and_strips_thinking()
    {
        var fake = new FakeOllama(ChatAnswer, """{"models":[{"name":"gemma4:12b","model":"gemma4:12b","size":1000,"size_vram":750}]}""");

        var run = await Bench(fake).RunAsync(Case("a"), "gemma4:12b", think: false, keepAlive: "10m", CancellationToken.None);

        Assert.Null(run.Error);
        Assert.Equal("Buy a Black King Bar.", run.Answer);
        Assert.Equal(50, run.TokensPerSecond); // 50 tokens in 1 second.
        Assert.Equal(2, run.LoadSeconds);
        Assert.Equal(300, run.PromptTokens);
        Assert.Equal(0.75, run.GpuShare);

        var chat = Assert.Single(fake.Chats);
        Assert.Equal("gemma4:12b", chat.GetProperty("model").GetString());
        Assert.False(chat.GetProperty("think").GetBoolean());
        Assert.Equal("10m", chat.GetProperty("keep_alive").GetString());
        Assert.Equal(100, chat.GetProperty("options").GetProperty("num_predict").GetInt32());
    }

    [Fact]
    public async Task Bench_reports_a_missing_model_instead_of_throwing()
    {
        var fake = new FakeOllama("""{"error":"model \"nope\" not found"}""", status: HttpStatusCode.NotFound);

        var run = await Bench(fake).RunAsync(Case("a"), "nope", think: false, keepAlive: "0", CancellationToken.None);

        Assert.Contains("ollama pull nope", run.Error);
        Assert.Equal("", run.Answer);
    }

    [Fact]
    public async Task Runner_asks_every_model_every_case_and_unloads_each_model_after_its_last_case()
    {
        var fake = new FakeOllama(ChatAnswer);
        var runner = new EvalRunner(Bench(fake), [new LengthEvaluator()]);
        var cases = new[] { Case("a"), Case("b", Feature.GamePlan) };

        var runs = await runner.RunAsync(cases, new BenchPlan { Models = ["m1", "m2"] }, CancellationToken.None);

        Assert.Equal(4, runs.Count);
        // Per model: a warm-up, then the two cases; the last one unloads the model ("0").
        Assert.Equal(6, fake.Chats.Count);
        Assert.Equal(["10m", "10m", "0", "10m", "10m", "0"], fake.Chats.Select(c => c.GetProperty("keep_alive").GetString()));
        // Thinking by default only for the long features.
        Assert.False(runs.Single(r => r.Model == "m1" && r.Case.Id == "a").Think);
        Assert.True(runs.Single(r => r.Model == "m1" && r.Case.Id == "b").Think);
        Assert.All(runs, r => Assert.Equal(1.0, r.Scores["length"].Value));
    }

    private sealed class ThrowingEvaluator : IEvaluator
    {
        public string Name => "broken";
        public Task<EvalScore?> ScoreAsync(EvalCase c, string answer, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    [Fact]
    public async Task A_broken_evaluator_scores_zero_with_the_reason_instead_of_stopping_the_run()
    {
        var runner = new EvalRunner(Bench(new FakeOllama(ChatAnswer)), [new ThrowingEvaluator()]);

        var run = Assert.Single(await runner.RunAsync([Case("a")], new BenchPlan { Models = ["m"], WarmUp = false }, CancellationToken.None));

        Assert.Equal(0, run.Scores["broken"].Value);
        Assert.Contains("boom", run.Scores["broken"].Note);
    }

    [Theory]
    [InlineData(20, 1.0)]
    [InlineData(30, 1.0)]
    [InlineData(45, 0.5)]
    [InlineData(90, 0.0)]
    public async Task Length_score_drops_past_the_limit(int words, double expected)
    {
        var answer = string.Join(' ', Enumerable.Repeat("word", words));

        var score = await new LengthEvaluator().ScoreAsync(Case("a"), answer, CancellationToken.None);

        Assert.Equal(expected, score!.Value);
    }

    [Fact]
    public async Task Length_uses_the_cases_own_limit_and_skips_reviews()
    {
        var custom = Case("a") with { Expect = new EvalExpectations { MaxWords = 5 } };

        Assert.Equal("10/5 words", (await new LengthEvaluator().ScoreAsync(custom, string.Join(' ', Enumerable.Repeat("w", 10)), default))!.Note);
        Assert.Null(await new LengthEvaluator().ScoreAsync(Case("b", Feature.Reviews), "long review", default));
    }

    [Fact]
    public void Report_summarizes_per_model_and_feature_and_writes_a_safe_csv()
    {
        var c = Case("a");
        BenchRun Run(string model, double seconds, double score) => new()
        {
            Case = c, Model = model, Answer = "Buy BKB, then \"Linken's\"", Seconds = seconds, TokensPerSecond = 40, GpuShare = 1,
            Scores = new() { ["length"] = new EvalScore(score) },
        };
        var runs = new List<BenchRun>
        {
            Run("slow", 9, 1), Run("fast", 1, 0.5), Run("fast", 3, 1),
            new() { Case = c, Model = "fast", Error = "timed out, try later" },
        };

        var summary = EvalReport.Summarize(runs);

        Assert.Equal(["fast", "slow"], summary.Select(s => s.Model)); // Fastest first.
        var fast = summary[0];
        Assert.Equal((2, 1), (fast.Answers, fast.Failures));
        Assert.Equal(2, fast.MedianSeconds);
        Assert.Equal(0.75, fast.MeanScores["length"]);

        var csv = EvalReport.Csv(runs).Split('\n');
        Assert.StartsWith("case,feature,model,think,seconds", csv[0]);
        Assert.EndsWith(",length", csv[0].TrimEnd('\r'));
        Assert.Contains("\"timed out, try later\"", csv[4]);
        Assert.Contains(",1.5,", EvalReport.Csv([Run("x", 1.5, 1)])); // Dot decimals on any Windows language.

        var md = EvalReport.Markdown(summary);
        Assert.Contains("| live_tips | fast | 2 | 1 | 2 | 40 | 100% | 0.75 |", md);
    }
}
