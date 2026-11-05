namespace AICore.Providers;

// The local sampler's temperature and presence penalty for one job; a hosted provider samples its own way.
public sealed record Sampling(double Temperature, double PresencePenalty)
{
    // The low temperature and no presence penalty the profile lab measured as the most accurate for facts.
    public static Sampling Factual { get; } = new(0.2, 0.0);

    // Dialogue: warmer, with a light presence penalty, since speakers name each other and echo each other's words.
    public static Sampling Dialogue { get; } = new(0.8, 0.5);

    // Qwen's recommended non-thinking settings, which a request without its own sampling takes.
    public static Sampling Production { get; } = new(0.7, 1.5);
}

// One structured completion. Name is the request name a job is known by to the providers (describe_art, converse,
// ...): it keys the tier, the effort, the verbosity and the prompt cache key. Instructions is the system text (may be
// empty), Prompt the user text, Shape the reply's form (the closed JSON schema and the GBNF grammar), Language the
// language the prompt is written in. Sampling null keeps the local sampler's production settings. MaxTokens bounds
// the reply where a provider takes a bound; Timeout bounds the request.
public sealed record StructuredRequest(
    string Name,
    string Instructions,
    string Prompt,
    ReplyShape Shape,
    SupportedLanguage Language,
    Sampling? Sampling,
    int MaxTokens,
    TimeSpan Timeout)
{
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(180);

    // The prompt as the local model reads it: the instructions, a blank line, then the prompt.
    public string Combined => Instructions.Length > 0 ? Instructions + "\n\n" + Prompt : Prompt;
}

// What a provider reported for one request; a field is null when it reported nothing for it.
public sealed record Usage(long? InputTokens = null, long? OutputTokens = null, long? CachedTokens = null, long? ReasoningTokens = null)
{
    public static Usage None { get; } = new();

    public Usage Plus(Usage other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new Usage(Sum(InputTokens, other.InputTokens), Sum(OutputTokens, other.OutputTokens), Sum(CachedTokens, other.CachedTokens), Sum(ReasoningTokens, other.ReasoningTokens));
    }

    private static long? Sum(long? a, long? b) => a is null ? b : b is null ? a : a + b;
}

// The reply text as the provider returned it, what it reported about the request, and the model that answered.
public sealed record StructuredReply(string Text, Usage Usage, string Model);
