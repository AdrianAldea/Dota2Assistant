using Dota2Assistant.Core.Coach;
using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Draft;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Knowledge;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Dota2Assistant.Api.Tests;

/// <summary>
/// The assistant running in memory: no background services (no OpenDota, no Ollama), a fake coach, files in a temp
/// folder, and the small hero and item set from <see cref="TestData"/> (unless <paramref name="loadData"/> is false).
/// </summary>
public sealed class TestApp(bool loadData = true, bool coachConfigured = true) : WebApplicationFactory<Program>
{
    public const string Token = "dota2assistant-local-token";

    public FakeCoach Coach { get; } = new() { Configured = coachConfigured };
    public FakeEmbedder Embedder { get; } = new();
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"d2a-tests-{Guid.NewGuid():N}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Folder);
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            // Background loops would call OpenDota and Ollama; each has its own tests.
            services.RemoveAll<IHostedService>();
            services.RemoveAll<ICoachLlm>();
            services.AddSingleton<ICoachLlm>(Coach);
            services.RemoveAll<ReviewStore>();
            services.AddSingleton(new ReviewStore(Path.Combine(Folder, "reviews.json")));
            services.RemoveAll<HeroPool>();
            services.AddSingleton(new HeroPool(Path.Combine(Folder, "hero-pool.json")));
            services.RemoveAll<DotaDataCache>();
            services.AddSingleton(new DotaDataCache(Path.Combine(Folder, "dota-data.json")));
            // Every feature on, saved in the temp folder rather than the real %LOCALAPPDATA%.
            services.RemoveAll<FeatureSwitches>();
            services.AddSingleton(new FeatureSwitches(Path.Combine(Folder, "features.json")));
            // The knowledge index in the temp folder, with a fake embedding model instead of Ollama.
            services.RemoveAll<KnowledgeStore>();
            services.AddSingleton(new KnowledgeStore(Path.Combine(Folder, "knowledge.db")));
            services.RemoveAll<IEmbedder>();
            services.AddSingleton<IEmbedder>(Embedder);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        if (loadData) host.Services.GetRequiredService<DotaDataRepository>().Replace(TestData.Data());
        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
    }

    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
}

/// <summary>A coach that answers from a list, records what it was asked, and can be told to fail.</summary>
public sealed class FakeCoach : ICoachLlm
{
    private readonly Lock _lock = new();

    public bool Configured { get; set; } = true;
    public Func<string, string, string> Answer { get; set; } = (_, _) => "A fine answer.";
    public Exception? Error { get; set; }
    public TaskCompletionSource? Gate { get; set; }
    public List<(string System, string Prompt, LlmCall? Call)> Calls { get; } = [];

    public string Provider => "Fake";
    public bool IsConfigured => Configured;
    public string SetupHint => "Set up the fake coach.";
    public LlmCall Fast => new("fake-fast", 100, null);
    public LlmCall Smart => new("fake-smart", 400, null);

    public async Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
    {
        lock (_lock) Calls.Add((system, prompt, call));
        if (Gate is { } gate) await gate.Task.WaitAsync(ct);
        if (Error is { } error) throw error;
        return Answer(system, prompt);
    }

    public string LastPrompt { get { lock (_lock) return Calls[^1].Prompt; } }
}

/// <summary>
/// An embedding model for tests: each text becomes a vector of how often it names each word in <see cref="Words"/>,
/// so texts that share words are close, as with a real model, and the results are predictable.
/// </summary>
public sealed class FakeEmbedder : IEmbedder
{
    public static readonly string[] Words = ["axe", "riki", "lion", "lane", "counters", "bane", "legion"];

    public Exception? Error { get; set; }
    public List<string> Queries { get; } = [];
    public string Model => "fake-embed";

    public Task<float[][]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
        Task.FromResult(texts.Select(Vector).ToArray());

    public Task<float[]> EmbedQueryAsync(string text, CancellationToken ct)
    {
        Queries.Add(text);
        return Error is { } error ? Task.FromException<float[]>(error) : Task.FromResult(Vector(text));
    }

    public static float[] Vector(string text)
    {
        var lower = text.ToLowerInvariant();
        // The extra 0.1 keeps a text without any of the words from being a zero vector.
        return [.. Words.Select(w => (float)(lower.Split(w).Length - 1)), 0.1f];
    }
}
