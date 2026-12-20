using Dota2Assistant.Api.Coach;
using Dota2Assistant.Api.Data;
using Dota2Assistant.Api.Detection;
using Dota2Assistant.Api.Endpoints;
using Dota2Assistant.Api.Knowledge;
using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Detection;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Eval;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.Items;
using Dota2Assistant.Core.Knowledge;
using Dota2Assistant.Core.OpenDota;
using Dota2Assistant.Core.State;
using Dota2Assistant.Core.Stratz;

var builder = WebApplication.CreateBuilder(args);

var openDotaOptions = builder.Configuration.GetSection(OpenDotaOptions.Section).Get<OpenDotaOptions>() ?? new();

builder.Services.AddSingleton(TimeProvider.System);

// An on/off switch per feature (Settings tab), saved to features.json. The old appsettings flags are only the
// starting values, used until a feature is switched on the Settings tab for the first time.
var coachDefaults = builder.Configuration.GetSection(CoachOptions.Section).Get<CoachOptions>() ?? new();
var draftDefaults = builder.Configuration.GetSection(DraftOptions.Section).Get<DraftOptions>() ?? new();
builder.Services.AddSingleton(new FeatureSwitches(
    builder.Configuration["Features:Path"] is { Length: > 0 } featuresPath ? featuresPath : FeatureSwitches.DefaultPath(),
    new Dictionary<string, bool>
    {
        [Feature.LiveTips] = coachDefaults.LiveTips,
        [Feature.Reviews] = coachDefaults.AutoReview,
        [Feature.SmartItems] = coachDefaults.SmartItems,
        [Feature.HeroPool] = draftDefaults.UseHeroPool,
        [Feature.RecordPrompts] = coachDefaults.RecordPrompts,
    }));

// Step 1: live game state from Dota 2
builder.Services.AddSingleton<GameStateStore>();
builder.Services.AddSingleton<GameEventFormatter>();

// Step 2: hero and item data from OpenDota, cached on disk
builder.Services.AddSingleton(openDotaOptions);
// Singleton (not a typed client) so the rate limiter inside it is shared by all callers.
builder.Services.AddSingleton(sp =>
{
    var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(15) })
    {
        BaseAddress = new Uri(openDotaOptions.BaseUrl),
        Timeout = TimeSpan.FromSeconds(30),
    };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Dota2Assistant/0.2 (+https://github.com/AdrianAldea/Dota2Assistant)");
    return new OpenDotaClient(http, openDotaOptions, sp.GetRequiredService<TimeProvider>());
});
builder.Services.AddSingleton(new DotaDataCache(
    string.IsNullOrWhiteSpace(openDotaOptions.CachePath) ? DotaDataCache.DefaultPath() : openDotaOptions.CachePath));
builder.Services.AddSingleton<DotaDataRepository>();
builder.Services.AddSingleton<DotaDataUpdater>();
builder.Services.AddHostedService<DotaDataRefreshService>();

// Step 3: pick suggestions
builder.Services.AddSingleton(builder.Configuration.GetSection(DraftOptions.Section).Get<DraftOptions>() ?? new());
// Your hero pool from OpenDota, used as automatic comfort heroes.
builder.Services.AddSingleton(new HeroPool(HeroPool.DefaultPath()));
builder.Services.AddSingleton<HeroPoolService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HeroPoolService>());
builder.Services.AddSingleton<PickSuggester>();
builder.Services.AddSingleton<CurrentDraft>();

// Step 4: item suggestions
builder.Services.AddSingleton<ItemSuggester>();

// Step 5: AI coach. A free local Ollama model by default, or Claude with an Anthropic API key.
var coachOptions = builder.Configuration.GetSection(CoachOptions.Section).Get<CoachOptions>() ?? new();
var claudeOptions = builder.Configuration.GetSection(ClaudeOptions.Section).Get<ClaudeOptions>() ?? new();
if (string.IsNullOrWhiteSpace(claudeOptions.ApiKey))
    claudeOptions.ApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
var ollamaOptions = builder.Configuration.GetSection(OllamaOptions.Section).Get<OllamaOptions>() ?? new();
builder.Services.AddSingleton(coachOptions);
builder.Services.AddSingleton(claudeOptions);
builder.Services.AddSingleton(ollamaOptions);
// The game plan thinks longer, and a local model may first have to load into video memory, so allow more than 30 seconds.
ICoachLlm realCoach = coachOptions.UseClaude
    ? new ClaudeClient(new HttpClient { BaseAddress = new Uri(claudeOptions.BaseUrl), Timeout = TimeSpan.FromSeconds(90) }, claudeOptions)
    : new OllamaClient(new HttpClient { BaseAddress = new Uri(ollamaOptions.BaseUrl), Timeout = TimeSpan.FromSeconds(180) }, ollamaOptions);
// Every coach call goes through the recorder. It only saves a copy while "Record coach questions" is on (Settings tab),
// to collect real test cases for the model test bench (tools/Dota2Assistant.Eval).
builder.Services.AddSingleton<ICoachLlm>(sp => new RecordingCoachLlm(realCoach, sp.GetRequiredService<FeatureSwitches>(),
    string.IsNullOrWhiteSpace(coachOptions.RecordFolder) ? EvalCaseFiles.DefaultFolder() : coachOptions.RecordFolder));
builder.Services.AddSingleton<GamePlanBuilder>();
builder.Services.AddSingleton<CoachAnswerCache>();
// Live tips during the match: rules pick the moment, the model writes one sentence.
builder.Services.AddSingleton<LiveTipFeed>();
builder.Services.AddSingleton<LiveCoach>();
builder.Services.AddHostedService<LiveCoachService>();
// Post-match reviews from OpenDota, saved to disk so later reviews can spot habits.
builder.Services.AddSingleton(new ReviewStore(ReviewStore.DefaultPath()));
builder.Services.AddSingleton<MatchFactsBuilder>();
builder.Services.AddSingleton<MatchReviewer>();
builder.Services.AddSingleton<PostMatchReviewService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PostMatchReviewService>());

// Step 6: knowledge index (RAG). STRATZ pub stats for your rank, turned into notes, embedded by a local Ollama model
// and saved in a SQLite file. The coach searches it before the game plan, "Why?" and in-game questions.
var stratzOptions = builder.Configuration.GetSection(StratzOptions.Section).Get<StratzOptions>() ?? new();
if (!stratzOptions.HasToken)
    stratzOptions.Token = Environment.GetEnvironmentVariable("STRATZ_API_TOKEN");
var knowledgeOptions = builder.Configuration.GetSection(KnowledgeOptions.Section).Get<KnowledgeOptions>() ?? new();
builder.Services.AddSingleton(stratzOptions);
builder.Services.AddSingleton(knowledgeOptions);
builder.Services.AddSingleton<IStratzSource>(new StratzClient(
    new HttpClient { BaseAddress = new Uri(stratzOptions.BaseUrl), Timeout = TimeSpan.FromSeconds(60) }, stratzOptions));
// Same Ollama server as the coach, even when the coach itself uses Claude: embeddings stay free and local.
builder.Services.AddSingleton<IEmbedder>(new OllamaEmbedder(
    new HttpClient { BaseAddress = new Uri(ollamaOptions.BaseUrl), Timeout = TimeSpan.FromSeconds(120) }, knowledgeOptions));
builder.Services.AddSingleton(new KnowledgeStore(
    string.IsNullOrWhiteSpace(knowledgeOptions.Path) ? KnowledgeStore.DefaultPath() : knowledgeOptions.Path));
builder.Services.AddSingleton<KnowledgeIndexer>();
builder.Services.AddSingleton<KnowledgeRetriever>();
builder.Services.AddSingleton<KnowledgeService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<KnowledgeService>());

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = GsiJson.Options.PropertyNamingPolicy;
    o.SerializerOptions.DefaultIgnoreCondition = GsiJson.Options.DefaultIgnoreCondition;
    o.SerializerOptions.WriteIndented = true;
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
});

// Step 7: automatic enemy detection (experimental, off by default)
builder.Services.AddSingleton(builder.Configuration.GetSection(DetectionOptions.Section).Get<DetectionOptions>() ?? new());
builder.Services.AddHttpClient("steam", http => http.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<EnemyDetectionService>();
// Heroes the overlay recognizes on the Dota screen
builder.Services.AddSingleton<ScreenDraft>();
// Enemy items the overlay reads from the bottom HUD when you click an enemy hero.
builder.Services.AddSingleton<EnemyItemLog>();
builder.Services.AddSingleton<HeroAbilities>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<EnemyDetectionService>());

var app = builder.Build();

var expectedToken = app.Configuration["Gsi:AuthToken"];
if (string.IsNullOrWhiteSpace(expectedToken))
    throw new InvalidOperationException("Gsi:AuthToken is missing from configuration. It must match the token in the Dota 2 cfg file.");

// The draft page lives in wwwroot/index.html and is served at /.
app.UseDefaultFiles();
// no-cache = check for a newer copy on every load, so the browser and the overlay never show an old page after an update.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-cache",
});

app.MapGet("/health", () => Results.Ok(new { service = "Dota2Assistant", status = "running" }));
app.MapGsiEndpoints(expectedToken);
app.MapDataEndpoints();
app.MapDraftEndpoints();
app.MapProfileEndpoints();
app.MapItemEndpoints();
app.MapCoachEndpoints();
app.MapDetectionEndpoints();
app.MapFeatureEndpoints();
app.MapKnowledgeEndpoints();

app.Run();

// Lets the API tests start the app in memory (WebApplicationFactory<Program>).
public partial class Program;
