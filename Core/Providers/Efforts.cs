namespace AICore.Providers;

// How long a hosted reasoning model thinks and how much it writes, by request name. The fast jobs ask for little
// thought: a conversation plays only while the moment lasts, and the memory pass and translations run often. The
// origin, which every later job about the pawn builds on, runs at medium. A job not listed leaves ChatGPT at the
// model's default and runs Claude Code at DefaultClaudeEffort.
public static class Efforts
{
    public const string DefaultClaudeEffort = "low";

    // The ladder a provider steps along when its model refuses a value.
    public static IReadOnlyList<string> EffortLadder { get; } = ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    public static IReadOnlyList<string> VerbosityLadder { get; } = ["low", "medium", "high"];

    private static readonly Dictionary<string, string> ReasoningEfforts = new(StringComparer.Ordinal)
    {
        ["converse"] = "low",
        ["consolidate"] = "low",
        ["translate_texts"] = "low",
        ["write_origin"] = "medium",
    };

    private static readonly Dictionary<string, string> Verbosities = new(StringComparer.Ordinal)
    {
        ["converse"] = "low",
    };

    // The reasoning effort for a request name, or null to leave the model's default.
    public static string? Effort(string requestName)
    {
        ArgumentNullException.ThrowIfNull(requestName);
        return ReasoningEfforts.TryGetValue(requestName, out var effort) ? effort : null;
    }

    // The verbosity for a request name, or null to leave the model's default.
    public static string? Verbosity(string requestName)
    {
        ArgumentNullException.ThrowIfNull(requestName);
        return Verbosities.TryGetValue(requestName, out var verbosity) ? verbosity : null;
    }

    // Claude Code's --effort: the job's, or the least for a job not listed.
    public static string ClaudeEffort(string requestName) => Effort(requestName) ?? DefaultClaudeEffort;
}
