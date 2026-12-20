using System.Diagnostics;
using Dota2Assistant.Core.Eval;
using Dota2Assistant.Core.Features;

namespace Dota2Assistant.Core.Coach;

/// <summary>
/// Wraps the real coach (Ollama or Claude) and, while the "Record coach questions" switch is on, saves every question
/// and answer as an <see cref="EvalCase"/> file. Those files are the test cases for the model test bench
/// (tools/Dota2Assistant.Eval), so models are compared on real questions from your own games.
/// It changes nothing about the answer: it only writes a copy after the answer arrives.
/// </summary>
public sealed class RecordingCoachLlm(ICoachLlm inner, FeatureSwitches features, string folder, TimeProvider? time = null) : ICoachLlm
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Provider => inner.Provider;
    public bool IsConfigured => inner.IsConfigured;
    public string SetupHint => inner.SetupHint;
    public LlmCall Fast => inner.Fast;
    public LlmCall Smart => inner.Smart;

    /// <summary>Where the cases are saved, for the Settings tab and the README.</summary>
    public string Folder => folder;

    public async Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null)
    {
        // Checked before asking, so turning the switch off mid-question never leaves half a recording.
        var record = features.IsOn(Feature.RecordPrompts);
        var watch = Stopwatch.StartNew();
        var answer = await inner.AskAsync(system, prompt, ct, call);
        if (!record) return answer;

        // The same default the inner client uses when no call is given (live tips pass none).
        var used = call ?? inner.Fast;
        try
        {
            EvalCaseFiles.Save(folder, new EvalCase
            {
                Feature = EvalCaseFiles.FeatureOf(system),
                System = system,
                Prompt = prompt,
                MaxTokens = used.MaxTokens,
                RecordedModel = used.Model,
                RecordedAnswer = answer,
                RecordedSeconds = Math.Round(watch.Elapsed.TotalSeconds, 2),
                RecordedAt = _time.GetLocalNow(),
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A full disk must never cost you the answer during a match.
        }
        return answer;
    }
}
