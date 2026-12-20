namespace Dota2Assistant.Core.Coach;

/// <summary>Which model to use for one request, and how much room it gets. Effort is only used by Claude.</summary>
public sealed record LlmCall(string Model, int MaxTokens, string? Effort);

/// <summary>A language model that turns our facts into advice: a local Ollama model or Claude.</summary>
public interface ICoachLlm
{
    /// <summary>"Ollama" or "Claude", shown on the pages.</summary>
    string Provider { get; }

    bool IsConfigured { get; }

    /// <summary>What to do when <see cref="IsConfigured"/> is false.</summary>
    string SetupHint { get; }

    /// <summary>Settings for quick live answers.</summary>
    LlmCall Fast { get; }

    /// <summary>Settings for the longer pre-game plan and post-match review.</summary>
    LlmCall Smart { get; }

    /// <summary>Asks with <see cref="Fast"/> unless <paramref name="call"/> says otherwise. Throws HttpRequestException on failure.</summary>
    Task<string> AskAsync(string system, string prompt, CancellationToken ct, LlmCall? call = null);
}

public sealed class CoachOptions
{
    public const string Section = "Coach";

    /// <summary>"Ollama" (free, runs on your PC, the default) or "Claude" (needs an Anthropic API key).</summary>
    public string Provider { get; set; } = "Ollama";

    /// <summary>Short tips during the match, at key moments (deaths, Roshan, power spikes...). Free with Ollama.</summary>
    public bool LiveTips { get; set; } = true;

    /// <summary>At least this long between two tips, so they never spam you. Urgent tips may come after a third of it.</summary>
    public int TipIntervalSeconds { get; set; } = 120;

    /// <summary>Review each match by itself after it ends (needs OpenDota to have it, usually a few minutes).</summary>
    public bool AutoReview { get; set; } = true;

    /// <summary>The coach re-ranks the item suggestions for your exact game (overlay and Items tab).</summary>
    public bool SmartItems { get; set; } = true;

    /// <summary>
    /// Starting value of the "Record coach questions" switch: saves each question and answer as a test case for the
    /// model test bench. Off by default; turn it on for a few matches when you want new test cases.
    /// </summary>
    public bool RecordPrompts { get; set; }

    /// <summary>Where recorded questions go. Empty = %LOCALAPPDATA%\Dota2Assistant\eval-cases.</summary>
    public string? RecordFolder { get; set; }

    public bool UseClaude => string.Equals(Provider?.Trim(), "Claude", StringComparison.OrdinalIgnoreCase);
}
