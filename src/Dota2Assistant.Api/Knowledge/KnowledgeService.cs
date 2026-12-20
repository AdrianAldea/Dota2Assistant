using Dota2Assistant.Core.Data;
using Dota2Assistant.Core.Features;
using Dota2Assistant.Core.Knowledge;
using Dota2Assistant.Core.Stratz;

namespace Dota2Assistant.Api.Knowledge;

/// <summary>
/// Runs the knowledge index (RAG) inside the assistant:
/// - builds it from STRATZ by itself when it is missing or a week old (once you have set a STRATZ token),
///   or when you ask with POST /knowledge/rebuild;
/// - finds the notes for a coach prompt (<see cref="NotesForAsync"/>), never failing the prompt if search fails.
/// </summary>
public sealed class KnowledgeService(
    KnowledgeIndexer indexer,
    KnowledgeRetriever retriever,
    KnowledgeStore store,
    IEmbedder embedder,
    StratzOptions stratz,
    DotaDataRepository data,
    FeatureSwitches features,
    TimeProvider clock,
    ILogger<KnowledgeService> log) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);
    public static readonly TimeSpan RebuildAfter = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(6);

    /// <summary>A search must never hold up the coach for long: without notes the prompt is just as before.</summary>
    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    private Task? _rebuild;
    private DateTimeOffset _nextAutoTry;

    /// <summary>What the last or current rebuild is doing ("Embedding 250 notes…"), for GET /knowledge/status.</summary>
    public string? Progress { get; private set; }

    /// <summary>Why the last rebuild failed, or null.</summary>
    public string? LastError { get; private set; }

    public bool IsRebuilding { get { lock (_lock) return _rebuild is { IsCompleted: false }; } }

    /// <summary>The STRATZ part of the index, or null when it was never built.</summary>
    public KnowledgeSourceInfo? StratzInfo => store.Sources().FirstOrDefault(s => s.Source == StratzChunker.Source);

    /// <summary>
    /// True when the STRATZ notes are missing, a week old, or were built for another bracket or embedding model
    /// (vectors from two models can't be compared, so a new model means embedding everything again).
    /// </summary>
    public bool NeedsRebuild => StratzInfo is not { } info
        || clock.GetUtcNow() - info.BuiltAt > RebuildAfter
        || info.Model != embedder.Model
        || info.Detail != StratzOptions.Describe(stratz.BracketOrNull);

    /// <summary>Starts a rebuild in the background. Returns false when one is already running.</summary>
    public bool TryStartRebuild()
    {
        lock (_lock)
        {
            if (_rebuild is { IsCompleted: false }) return false;
            LastError = null;
            Progress = "Starting";
            // Not tied to a request: the rebuild takes a minute or two and goes on after the request has answered.
            _rebuild = Task.Run(RebuildAsync);
            return true;
        }
    }

    /// <summary>Waits for the running rebuild, if any (tests).</summary>
    public Task WaitAsync() { lock (_lock) return _rebuild ?? Task.CompletedTask; }

    private async Task RebuildAsync()
    {
        try
        {
            var heroes = data.Heroes.ToDictionary(h => h.Id, h => h.LocalizedName);
            var count = await indexer.RebuildStratzAsync(heroes, new Progress<string>(p => Progress = p), CancellationToken.None);
            Progress = $"Done: {count} notes";
            log.LogInformation("Knowledge index rebuilt from STRATZ: {Count} notes", count);
        }
        catch (Exception ex)
        {
            // Everything is caught: the rebuild runs on its own task, and the old index stays usable.
            LastError = ex.Message;
            Progress = null;
            log.LogWarning("Knowledge index rebuild failed: {Error}", ex.Message);
        }
    }

    /// <summary>
    /// The notes to add to a coach prompt, or null when the feature is off, the index is empty, or the search failed.
    /// </summary>
    /// <param name="question">What to search for, in words. It is embedded and compared with every note.</param>
    /// <param name="heroNames">Heroes in the question. Only notes about them are searched (any name form; unknown names are ignored).</param>
    public async Task<IReadOnlyList<string>?> NotesForAsync(string question, IEnumerable<string> heroNames, CancellationToken ct)
    {
        if (!features.IsOn(Feature.Knowledge) || !retriever.HasNotes) return null;
        var heroIds = heroNames.Select(n => data.Resolve(n)?.Id).OfType<int>().Distinct().ToList();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(SearchTimeout);
            var hits = await retriever.SearchAsync(question, heroIds, timeout.Token);
            return hits.Count == 0 ? null : hits.Select(h => h.Chunk.Text).ToList();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Knowledge search failed, answering without it: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>Rebuilds by itself once hero data is loaded, when the index is missing or old. Checked every hour.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        var nextCheck = DateTimeOffset.MinValue;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var now = clock.GetUtcNow();
                if (now < nextCheck || now < _nextAutoTry) continue;
                if (!features.IsOn(Feature.Knowledge) || !stratz.HasToken || !data.IsLoaded) continue;
                nextCheck = now + CheckEvery;
                if (!NeedsRebuild || !TryStartRebuild()) continue;
                await WaitAsync();
                if (LastError is not null) _nextAutoTry = clock.GetUtcNow() + RetryAfterFailure;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // An error that escapes a background service stops the whole assistant, so none may escape.
                log.LogError(ex, "Knowledge index check failed");
            }
        }
    }
}
