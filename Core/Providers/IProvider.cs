namespace AICore.Providers;

// Whether the provider is taking requests, and what stops it when it is not.
public enum ProviderLimit
{
    Ok,
    PlanCap,
    Unavailable,
}

public static class ProviderLimits
{
    public static string WireName(ProviderLimit limit) => limit switch
    {
        ProviderLimit.Ok => "ok",
        ProviderLimit.PlanCap => "plan_cap",
        ProviderLimit.Unavailable => "unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(limit), limit, null),
    };
}

// What the mod shows for a provider: Account is the signed-in account's label ("local" for llamafile, the address
// for a server the player runs, empty while signed out), NeedsLogin says the player has to sign in or set up before
// the provider is usable, Limit says what stops requests when they are stopped, TierModels the model each tier runs
// on where the provider picks per task.
public sealed record ProviderStatus(
    string Name,
    bool Ready,
    string Account,
    string Model,
    int Requests = 0,
    long TokensIn = 0,
    long TokensOut = 0,
    ProviderLimit Limit = ProviderLimit.Ok,
    string LimitDetail = "",
    string LastError = "",
    bool NeedsLogin = false,
    IReadOnlyList<TierModel>? TierModels = null)
{
    // The status counted up by one request.
    public ProviderStatus Counting(Usage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return this with { Requests = Requests + 1, TokensIn = TokensIn + (usage.InputTokens ?? 0), TokensOut = TokensOut + (usage.OutputTokens ?? 0) };
    }

    // The same status in the shape the settings UI reads.
    public ProviderStatusView ToView() => new(Name, Ready, Account, Model, Requests, TokensIn, TokensOut, ProviderLimits.WireName(Limit), LimitDetail, LastError, NeedsLogin,
        TierModels is null ? null : [.. TierModels.Select(t => t.ToView())]);
}

// The codes a ProviderException carries, so the settings UI and the notices keep one vocabulary across providers.
public static class ProviderErrorCodes
{
    public const string SignedOut = "signed_out";
    public const string PlanRequired = "plan_required";
    public const string NotInstalled = "not_installed";
    public const string Unreachable = "unreachable";
    public const string KeyRefused = "key_refused";
    public const string NotFound = "not_found";
    public const string ServerError = "server_error";
    public const string BadRequest = "bad_request";
    public const string BadReply = "bad_reply";
    public const string Empty = "empty";
    public const string Unconfigured = "unconfigured";
    public const string NoModel = "no_model";
    public const string NoShape = "no_shape";
    public const string Unavailable = "unavailable";
    public const string Timeout = "timeout";
    public const string NotOnPlan = "not_on_plan";
    public const string NotManaged = "not_managed";
    public const string InUse = "in_use";
    public const string UnknownLogin = "unknown_login";
}

// The provider could not answer: not signed in, the plan's limit, the endpoint down, a rejected request. Code is the
// machine-readable reason (ProviderErrorCodes), HttpStatus the response's status when there was one (0 otherwise).
public sealed class ProviderException : Exception
{
    public ProviderException(string message, string code, int httpStatus = 0)
        : base(message)
    {
        Code = code;
        HttpStatus = httpStatus;
    }

    public ProviderException(string message, Exception inner, string code, int httpStatus = 0)
        : base(message, inner)
    {
        Code = code;
        HttpStatus = httpStatus;
    }

    public ProviderException(string message)
        : base(message)
    {
        Code = "";
    }

    public ProviderException(string message, Exception inner)
        : base(message, inner)
    {
        Code = "";
    }

    public ProviderException()
    {
        Code = "";
    }

    public string Code { get; }

    public int HttpStatus { get; }
}

// The reply did not fit the request's shape, after the retry it is allowed.
public sealed class StructuredReplyException : Exception
{
    public StructuredReplyException(string message)
        : base(message)
    {
    }

    public StructuredReplyException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public StructuredReplyException()
    {
    }
}

// Where a structured reply comes from. Every provider gives the same guarantee through Validation: a reply in the
// request's shape, or an exception. One that samples under the request's grammar (llamafile, a llama.cpp server)
// says so with ConstrainsReplies, and its replies are parsed without a schema check.
public interface IProvider
{
    // The provider's wire name (ModelProviders.WireName).
    string Name { get; }

    // How many requests the provider answers at once.
    int MaxConcurrentJobs { get; }

    // Whether the request's grammar shapes the sampling, so the reply fits by construction.
    bool ConstrainsReplies { get; }

    ProviderStatus Status { get; }

    // Called on the thread pool whenever Status changes; the host that runs the provider installs it.
    Action<ProviderStatus>? StatusChanged { get; set; }

    // One free completion of the prompt; Validation adds the shape check and the retry around it.
    Task<StructuredReply> CompleteAsync(StructuredRequest request, string prompt, CancellationToken token);
}
