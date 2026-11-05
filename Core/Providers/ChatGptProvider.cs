using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AICore.Diagnostics;

namespace AICore.Providers;

public enum ChatGptLoginState
{
    Pending,
    Done,
    Failed,
    Cancelled,
}

// A sign-in as the settings UI drives it: Leg 1 is the registration (or a plain reauthorization), Leg 2 the
// returning authorization under the issued client id that follows a registration whose one-time code was refused;
// BrowserLink is the page the browser opens for the current leg.
public sealed record ChatGptLoginStart(string LoginId, string BrowserLink, int Leg);

// ErrorCode is a machine-readable reason the UI can act on: plan_required when the plan does not allow other apps.
public sealed record ChatGptLoginStatus(ChatGptLoginState State, string Error, string ErrorCode, int Leg, string BrowserLink);

// What the settings UI asks of the ChatGPT account: the record on disk, the live status, a sign-in to start, poll
// and cancel, and the sign-out.
public interface IChatGptAccount
{
    ProviderStatus Status { get; }

    // The saved account as its record says, with no network: signed in once the plan permission was granted.
    ProviderAccountWire Account { get; }

    Task<ChatGptLoginStart> LoginStartAsync(CancellationToken token);

    ChatGptLoginStatus LoginStatus(string loginId);

    Task LoginCancelAsync(string loginId);

    // Forgets the account; true when OpenAI confirmed the session's revocation.
    Task<bool> LogoutAsync(CancellationToken token);
}

// The player's own ChatGPT plan through Sign in with ChatGPT. Inference goes to the public Responses API with the
// OAuth access token as the bearer, store false and stream true on every request as the plan route requires, the
// prompt as instructions plus one user input item, and the reply shaped by the request's JSON schema: text.format of
// type json_schema first, or a strict function tool named after the job when the route rejects the format. A request
// also carries its job's reasoning.effort and text.verbosity (Efforts) and a prompt_cache_key per job kind; a model
// that refuses a value is asked with the nearest one it takes, and one that refuses the setting goes without it
// (OptionMemory). A temporary failure (a throttle that is not the plan's limit, the 503s the SIWC errors page says to
// back off from) is asked again after a short, jittered, bounded wait that honours Retry-After; the plan's usage
// limit and an outage that outlasts the retries become the provider's Limit so the mod can show them and hold jobs;
// everything else is a ProviderException with OpenAI's code.
public sealed class ChatGptProvider(string providersDirectory, HttpClient http, Func<TimeSpan, CancellationToken, Task>? sleep = null, Func<DateTimeOffset>? clock = null, string pinned = "") : IProvider, IChatGptAccount
{
    public const int TransientAttempts = 4;
    public const int ListAttempts = 3;
    public static TimeSpan ListTimeout { get; } = TimeSpan.FromSeconds(10);
    public static TimeSpan ListBackoff { get; } = TimeSpan.FromSeconds(2);
    public static TimeSpan ListRetry { get; } = TimeSpan.FromSeconds(60);
    public static TimeSpan BackoffBase { get; } = TimeSpan.FromSeconds(1);
    public static TimeSpan BackoffCap { get; } = TimeSpan.FromSeconds(16);
    public static TimeSpan RetryAfterCap { get; } = TimeSpan.FromSeconds(60);
    // the returning leg's endings that mean the account's plan does not allow other apps: the player declined or the
    // page never came back (the upgrade page instead of the selector)
    private static readonly HashSet<string> PlanRequiredCodes = new(StringComparer.Ordinal) { "access_denied", "timeout" };
    private const string PlanRequiredMessage = "this ChatGPT plan does not include using it in other apps; Go, Plus or Pro is needed";

    private enum Shape
    {
        Format,
        Tool,
    }

    private sealed class PendingLogin(string id, ChatGptLogin login, string browserLink)
    {
        public string Id { get; } = id;
        public ChatGptLogin Login { get; set; } = login;
        public ChatGptLoginState State { get; set; }
        public string Error { get; set; } = "";
        public string ErrorCode { get; set; } = "";
        public int Leg { get; set; } = 1;
        public string BrowserLink { get; set; } = browserLink;
        public Task? Task { get; set; }

        public ChatGptLoginStatus Status => new(State, Error, ErrorCode, Leg, BrowserLink);
    }

    private readonly string credentialsPath = Path.Combine(providersDirectory, ChatGptAuth.CredentialsFile);
    private readonly string hostIdPath = Path.Combine(providersDirectory, ChatGptAuth.HostIdFile);
    private readonly string registrationPath = Path.Combine(providersDirectory, ChatGptAuth.RegistrationFile);
    private readonly Func<TimeSpan, CancellationToken, Task> wait = sleep ?? Task.Delay;
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Lock gate = new();
    private readonly OptionMemory efforts = new(ChatGptOption.Effort);
    private readonly OptionMemory verbosities = new(ChatGptOption.Verbosity);
    private readonly HashSet<string> refused = new(StringComparer.Ordinal);
    private ChatGptCredentials? credentials;
    private PendingLogin? login;
    private Shape shape = Shape.Format;
    // the route takes a prompt cache key until it refuses one
    private bool cacheKeys = true;
    // the account's listing (empty until one succeeds: ChatGptTiers.Known stands in), when it was last tried, and the
    // background retry while it keeps failing
    private IReadOnlyList<(string Slug, string Name)> listed = [];
    private DateTimeOffset listTriedAt = DateTimeOffset.MinValue;
    private Task? listing;
    private Task? refreshTask;
    private ProviderStatus status = new(ModelProviders.WireName(ModelProvider.ChatGpt), false, "", "", NeedsLogin: true);

    public string Name => ModelProviders.WireName(ModelProvider.ChatGpt);

    public int MaxConcurrentJobs => 2;

    public bool ConstrainsReplies => false;

    public ProviderStatus Status
    {
        get
        {
            lock (gate) return status;
        }
    }

    public Action<ProviderStatus>? StatusChanged { get; set; }

    // The response headers kept from the latest request: rate-limit and plan-usage families, request id, Retry-After.
    public IReadOnlyDictionary<string, string> LastHeaders { get; private set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The model the latest request went to.
    public string LastModel { get; private set; } = "";

    public string HostId => ChatGptAuth.HostId(hostIdPath);

    internal ChatGptCredentials? Credentials
    {
        get
        {
            lock (gate) return credentials;
        }
    }

    // The background listing in flight or last run, for tests.
    internal Task? Listing
    {
        get
        {
            lock (gate) return listing;
        }
    }

    // The current leg's state and nonce of a sign-in in progress, for tests that play the browser.
    internal string CurrentLoginState(string loginId)
    {
        lock (gate) return login is { } pending && string.Equals(pending.Id, loginId, StringComparison.Ordinal) ? pending.Login.Attempt?.State ?? "" : "";
    }

    internal string CurrentLoginNonce()
    {
        lock (gate) return login?.Login.Attempt?.Nonce ?? "";
    }

    internal bool UsesTool
    {
        get
        {
            lock (gate) return shape == Shape.Tool;
        }
    }

    public ProviderAccountWire Account
    {
        get
        {
            ChatGptCredentials? saved;
            try
            {
                saved = ChatGptCredentials.Load(credentialsPath);
            }
            catch (ChatGptAuthException error)
            {
                LogTool.Warning($"ChatGPT credentials ignored: {error.Message}");
                saved = null;
            }
            return saved is null
                ? new ProviderAccountWire(Name, false, "", "", "")
                : new ProviderAccountWire(Name, saved.PlanEnabled, saved.Email, "", ChatGptAuth.Timestamp(saved.ExpiresAt));
        }
    }

    // --- lifecycle ---

    // Loads the saved account and becomes ready when its plan permission holds; a stale token is refreshed. The host
    // id is created here, before any sign-in, and kept across sign-outs.
    public async Task StartAsync(CancellationToken token)
    {
        _ = HostId;
        ChatGptCredentials? saved;
        try
        {
            saved = ChatGptCredentials.Load(credentialsPath);
        }
        catch (ChatGptAuthException error)
        {
            LogTool.Warning($"ChatGPT credentials ignored: {error.Message}");
            saved = null;
        }
        lock (gate)
        {
            credentials = saved;
            Retable();
        }
        if (saved is not null && saved.Expiring(now()))
        {
            try
            {
                await RefreshAsync(token).ConfigureAwait(false);
            }
            catch (ChatGptAuthException error)
            {
                NoteError(error.Message);
                if (error.Terminal) Forget();
            }
        }
        Publish();
        if (Status.Ready) await ListOnSignInAsync(token).ConfigureAwait(false);
    }

    private void Publish()
    {
        Set(current =>
        {
            var plan = credentials?.PlanEnabled == true;
            return current with { Ready = plan, Account = credentials?.Email ?? "", NeedsLogin = !plan };
        });
    }

    // One change of the status under the lock, told to the host when it changed anything.
    private void Set(Func<ProviderStatus, ProviderStatus> change)
    {
        ProviderStatus after;
        lock (gate)
        {
            after = change(status);
            if (after == status) return;
            status = after;
        }
        StatusChanged?.Invoke(after);
    }

    private void NoteError(string message)
    {
        LogTool.Warning($"ChatGPT: {message}");
        Set(current => current with { LastError = message });
    }

    private void SetLimit(ProviderLimit limit, string detail) => Set(current => current with { Limit = limit, LimitDetail = detail });

    private void Forget()
    {
        lock (gate) credentials = null;
        File.Delete(credentialsPath);
        Publish();
    }

    // --- models ---

    // Lists the account's models on each sign-in (the first is the account's default, and the listing gives each
    // tier its model); a listing that fails is tried again in the background while the known models answer.
    private async Task ListOnSignInAsync(CancellationToken token)
    {
        if (!await ListModelsAsync(token).ConfigureAwait(false)) RelistLater(tried: true);
    }

    // One try at the account's listing; true when it answered.
    private async Task<bool> ListModelsAsync(CancellationToken token)
    {
        lock (gate) listTriedAt = now();
        try
        {
            _ = await ModelsAsync(token).ConfigureAwait(false);
        }
        catch (ProviderException error)
        {
            NoteError($"could not list models: {error.Message}");
            return false;
        }
        LogTool.Message("ChatGPT models by tier: " + string.Join(", ", Status.TierModels?.Select(entry => $"{Tiers.WireName(entry.Tier)} {entry.Model}") ?? []));
        return true;
    }

    // Asks for the listing in the background, ListAttempts tries in all with a backoff between them, unless a retry
    // runs or one was tried in the last ListRetry; tried says the first try just failed.
    private void RelistLater(bool tried = false)
    {
        lock (gate)
        {
            if (listing is { IsCompleted: false }) return;
            if (!tried && now() - listTriedAt < ListRetry) return;
            listing = Task.Run(() => RelistAsync(tried ? 1 : 0), CancellationToken.None);
        }
    }

    private async Task RelistAsync(int first)
    {
        for (var attempt = first; attempt < ListAttempts; attempt++)
        {
            if (attempt > 0) await wait(ListBackoff * Math.Pow(2, attempt - 1), CancellationToken.None).ConfigureAwait(false);
            if (Credentials is null || await ListModelsAsync(CancellationToken.None).ConfigureAwait(false)) return;
        }
    }

    // The tier table from the listing (or the known models while there is none), less the refused slugs; the
    // provider's model is the table's balanced one, the account's default. Called under the lock.
    private void Retable()
    {
        var table = TierModelsLocked();
        var fallback = table.FirstOrDefault(entry => entry.Tier == Tier.Balanced)?.Model ?? "";
        status = status with { TierModels = table, Model = pinned.Length > 0 ? pinned : fallback };
    }

    // The model each tier runs on: from the account's listing, or the known models while there is none, less the
    // slugs the route refused; a pinned model answers every tier.
    public IReadOnlyList<TierModel> TierModels()
    {
        lock (gate) return TierModelsLocked();
    }

    private IReadOnlyList<TierModel> TierModelsLocked()
    {
        if (pinned.Length > 0) return [.. Tiers.All.Select(tier => new TierModel(tier, pinned, pinned))];
        var offered = listed.Count > 0 ? listed : ChatGptTiers.Known;
        return ChatGptTiers.Table([.. offered.Where(entry => !refused.Contains(entry.Slug))]);
    }

    // Takes a slug the route refused as unknown out of the table; true when another model is left to ask.
    private bool SetAside(string slug)
    {
        bool left;
        bool relist;
        lock (gate)
        {
            if (pinned.Length > 0 || !refused.Add(slug)) return false;
            Retable();
            left = status.TierModels is { Count: > 0 };
            relist = listed.Count == 0;
        }
        LogTool.Warning($"ChatGPT does not offer {slug}; its jobs move to {(Status.Model.Length > 0 ? Status.Model : "no model")}");
        StatusChanged?.Invoke(Status);
        if (relist) RelistLater();
        return left;
    }

    // The account's model catalog, the entries meant for a picker, in the server's order.
    public async Task<IReadOnlyList<(string Slug, string Name)>> ModelsAsync(CancellationToken token)
    {
        var bearer = await BearerAsync(token).ConfigureAwait(false);
        HttpStatusCode code;
        string body;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(ListTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(ChatGptWire.ModelsUrl));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await http.SendAsync(request, bounded.Token).ConfigureAwait(false);
            code = response.StatusCode;
            body = await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            throw new ProviderException($"ChatGPT model listing failed: {ChatGptAuth.Describe(ex)}", ex, "network");
        }
        if (code != HttpStatusCode.OK) throw ErrorFrom((int)code, body);
        var models = ChatGptWire.ListedModels(body);
        if (models.Count > 0)
        {
            lock (gate)
            {
                listed = models;
                Retable();
            }
            StatusChanged?.Invoke(Status);
        }
        return models;
    }

    // The model this request goes to: its job's tier on the account's listing, else the default.
    public string ModelFor(StructuredRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var current = Status;
        var chosen = current.TierModels is { } table ? Tiers.ModelFor(table, request.Name) : "";
        return chosen.Length > 0 ? chosen : current.Model;
    }

    // --- sign-in ---

    // Begins a sign-in: the login id and the page for the browser. One sign-in runs at a time.
    public Task<ChatGptLoginStart> LoginStartAsync(CancellationToken token)
    {
        lock (gate)
        {
            if (login is { State: ChatGptLoginState.Pending } running) return Task.FromResult(new ChatGptLoginStart(running.Id, running.BrowserLink, running.Leg));
            var first = new ChatGptLogin(http, HostId, credentials, ChatGptAuth.RegisteredClientId(registrationPath), RetainRegistration);
            var link = first.Start();
            var pending = new PendingLogin(Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToUpperInvariant(), first, link);
            login = pending;
            pending.Task = Task.Run(() => FinishLoginAsync(pending), CancellationToken.None);
            return Task.FromResult(new ChatGptLoginStart(pending.Id, link, 1));
        }
    }

    // The issued client id of a registration whose one-time code failed: the next sign-in reauthorizes it instead of
    // registering the app once more, as the flow asks; signed-in credentials carry their own.
    internal void RetainRegistration(string clientId)
    {
        ChatGptAuth.WritePrivate(registrationPath, clientId + "\n");
        LogTool.Message("ChatGPT registered this app for the account; the issued client id is kept");
    }

    private async Task FinishLoginAsync(PendingLogin pending)
    {
        ChatGptCredentials signedIn;
        try
        {
            try
            {
                signedIn = await pending.Login.WaitAsync(null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (ChatGptAuthException error) when (RegistrationRefused(pending, error))
            {
                // the registration callback's code is not exchangeable: the returning authorization under the issued
                // client id is the leg that yields tokens, so it starts at once and the mod opens its page
                LogTool.Message("ChatGPT refused the registration leg's code; starting the returning authorization");
                var second = new ChatGptLogin(http, HostId, null, ChatGptAuth.RegisteredClientId(registrationPath));
                lock (gate)
                {
                    pending.BrowserLink = second.Start();
                    pending.Login = second;
                    pending.Leg = 2;
                }
                signedIn = await second.WaitAsync(null, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            lock (gate) pending.State = ChatGptLoginState.Cancelled;
            return;
        }
        catch (ChatGptAuthException error)
        {
            lock (gate)
            {
                pending.State = ChatGptLoginState.Failed;
                if (pending.Leg == 2 && PlanRequiredCodes.Contains(error.Code))
                {
                    // a registration whose code was refused, then a returning leg the account could not complete: the
                    // plan does not allow other apps to use it (a Free account), which is for the player to change
                    pending.ErrorCode = ProviderErrorCodes.PlanRequired;
                    pending.Error = $"{PlanRequiredMessage} ({error.Message})";
                }
                else pending.Error = error.Message;
            }
            NoteError($"sign-in failed (leg {pending.Leg.ToString(CultureInfo.InvariantCulture)}): {error.Message}");
            return;
        }
        lock (gate)
        {
            credentials = signedIn;
            pending.State = ChatGptLoginState.Done;
        }
        signedIn.Save(credentialsPath);
        Set(current => current with { LastError = "" });
        Publish();
        if (!signedIn.PlanEnabled)
        {
            NoteError("signed in, but ChatGPT plan use was not granted");
            return;
        }
        await ListOnSignInAsync(CancellationToken.None).ConfigureAwait(false);
    }

    // A registration leg whose one-time code the token endpoint refused, with the issued id retained.
    private bool RegistrationRefused(PendingLogin pending, ChatGptAuthException error) =>
        pending.Leg == 1
        && string.Equals(error.Code, "invalid_grant", StringComparison.Ordinal)
        && pending.Login.Attempt is { Registering: true }
        && ChatGptAuth.RegisteredClientId(registrationPath).Length > 0;

    public ChatGptLoginStatus LoginStatus(string loginId)
    {
        lock (gate)
        {
            if (login is null || !string.Equals(login.Id, loginId, StringComparison.Ordinal)) throw new ProviderException("no such sign-in", "unknown_login");
            return login.Status;
        }
    }

    public Task LoginCancelAsync(string loginId)
    {
        PendingLogin? pending;
        lock (gate)
        {
            if (login is null || !string.Equals(login.Id, loginId, StringComparison.Ordinal)) return Task.CompletedTask;
            pending = login;
            login = null;
        }
        return CancelLoginAsync(pending);
    }

    private static async Task CancelLoginAsync(PendingLogin pending)
    {
        pending.Login.Cancel();
        if (pending.Task is { } finishing)
        {
            try
            {
                await finishing.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ChatGptAuthException)
            {
                // cancelled
            }
        }
    }

    public async Task<bool> LogoutAsync(CancellationToken token)
    {
        PendingLogin? pending;
        ChatGptCredentials? saved;
        lock (gate)
        {
            pending = login;
            login = null;
            saved = credentials;
            credentials = null;
        }
        if (pending is not null) await CancelLoginAsync(pending).ConfigureAwait(false);
        var revoked = saved is null || await ChatGptAuth.RevokeAsync(http, saved, token).ConfigureAwait(false);
        File.Delete(credentialsPath);
        lock (gate)
        {
            // the next account brings its own listing
            listed = [];
            refused.Clear();
            status = status with { LastError = "", Limit = ProviderLimit.Ok, LimitDetail = "" };
            Retable();
        }
        Publish();
        StatusChanged?.Invoke(Status);
        return revoked;
    }

    // --- tokens ---

    private async Task<string> BearerAsync(CancellationToken token)
    {
        var current = Credentials;
        if (current is null || !current.PlanEnabled) throw new ProviderException("not signed in to ChatGPT", ProviderErrorCodes.SignedOut);
        if (current.Expiring(now()))
        {
            await RefreshAsync(token).ConfigureAwait(false);
            current = Credentials ?? throw new ProviderException("not signed in to ChatGPT", ProviderErrorCodes.SignedOut);
        }
        return current.AccessToken;
    }

    // One refresh at a time: callers that find one running await the same one.
    private Task RefreshAsync(CancellationToken token)
    {
        Task running;
        lock (gate)
        {
            if (refreshTask is null || refreshTask.IsCompleted) refreshTask = RefreshOnceAsync();
            running = refreshTask;
        }
        return running.WaitAsync(token);
    }

    private async Task RefreshOnceAsync()
    {
        var current = Credentials;
        if (current is null || !current.Expiring(now())) return;
        var refreshed = await ChatGptAuth.RefreshAsync(http, current, CancellationToken.None, now()).ConfigureAwait(false);
        lock (gate) credentials = refreshed;
        refreshed.Save(credentialsPath);
    }

    // A rejected token is refreshed whatever its stated expiry, once per request.
    private async Task RefreshRejectedAsync(CancellationToken token)
    {
        lock (gate)
        {
            if (credentials is not null) credentials = credentials with { ExpiresIn = 0 };
        }
        try
        {
            await RefreshAsync(token).ConfigureAwait(false);
        }
        catch (ChatGptAuthException failure)
        {
            if (failure.Terminal) Forget();
            throw new ProviderException($"sign in again: {failure.Message}", failure, ProviderErrorCodes.SignedOut, 401);
        }
    }

    // --- inference ---

    public async Task<StructuredReply> CompleteAsync(StructuredRequest request, string prompt, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(prompt);
        bool unlisted;
        lock (gate) unlisted = credentials is not null && listed.Count == 0;
        // the known models answer meanwhile
        if (unlisted) RelistLater();
        if (Status.Model.Length == 0)
        {
            _ = await BearerAsync(token).ConfigureAwait(false);
            throw new ProviderException("ChatGPT refused every model it was asked for", ProviderErrorCodes.NoModel);
        }
        var stopwatch = Stopwatch.StartNew();
        var deadline = now() + request.Timeout;
        var attempt = 1;
        var refreshed = false;
        while (true)
        {
            var bearer = await BearerAsync(token).ConfigureAwait(false);
            var body = Body(request, prompt, UsesTool ? Shape.Tool : Shape.Format);
            var model = ChatGptAuth.Text(body["model"]);
            LastModel = model;
            try
            {
                var (text, usage) = await StreamAsync(bearer, body, request.Timeout, token).ConfigureAwait(false);
                Set(current => current.Counting(usage));
                Log(request, body, usage, stopwatch.Elapsed, attempt);
                return new StructuredReply(text, usage, model);
            }
            catch (ProviderException error)
            {
                if (Relearn(body, error)) continue;
                if (error.HttpStatus == 401 && !refreshed)
                {
                    refreshed = true;
                    await RefreshRejectedAsync(token).ConfigureAwait(false);
                    continue;
                }
                if (ShapeRefused(error) || (ChatGptWire.ModelRefused(error) && SetAside(model))) continue;
                if (ChatGptWire.Transient(error))
                {
                    var pause = Backoff(attempt);
                    if (attempt < TransientAttempts && now() + pause < deadline)
                    {
                        LogTool.Message($"ChatGPT: {error.Message}; asking again in {pause.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s (attempt {(attempt + 1).ToString(CultureInfo.InvariantCulture)} of {TransientAttempts.ToString(CultureInfo.InvariantCulture)})");
                        attempt++;
                        await wait(pause, token).ConfigureAwait(false);
                        continue;
                    }
                    if (error.HttpStatus != 429) SetLimit(ProviderLimit.Unavailable, error.Message);
                }
                if (ChatGptWire.SignInAgainCodes.Contains(error.Code)) Forget();
                throw;
            }
        }
    }

    // The route rejected the text format: the strict tool carries the schema from here on.
    private bool ShapeRefused(ProviderException error)
    {
        if (!string.Equals(error.Code, ChatGptWire.UnsupportedCapabilityCode, StringComparison.Ordinal)) return false;
        lock (gate)
        {
            if (shape == Shape.Tool) return false;
            shape = Shape.Tool;
        }
        LogTool.Message($"ChatGPT rejected the text format ({error.Message}); asking through a tool instead");
        return true;
    }

    private static void Log(StructuredRequest request, JsonObject body, Usage usage, TimeSpan elapsed, int attempt)
    {
        var effort = ChatGptAuth.Text((body["reasoning"] as JsonObject)?["effort"]) is { Length: > 0 } e ? e : "default";
        var verbosity = ChatGptAuth.Text((body["text"] as JsonObject)?["verbosity"]) is { Length: > 0 } v ? v : "default";
        DevLog.Provider.Debug($"ChatGPT {request.Name} on {ChatGptAuth.Text(body["model"])} (effort {effort}, verbosity {verbosity}): {elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s, attempt {attempt.ToString(CultureInfo.InvariantCulture)}, {Count(usage.InputTokens)} tokens in ({Count(usage.CachedTokens)} cached), {Count(usage.OutputTokens)} out ({Count(usage.ReasoningTokens)} reasoning)");
    }

    private static string Count(long? tokens) => tokens?.ToString(CultureInfo.InvariantCulture) ?? "?";

    // The Responses request for one ask, in the shape the plan route accepts.
    public JsonObject Body(StructuredRequest request, string prompt, bool tool) => Body(request, prompt, tool ? Shape.Tool : Shape.Format);

    private JsonObject Body(StructuredRequest request, string prompt, Shape asked)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelFor(request);
        var body = new JsonObject { ["model"] = model };
        if (request.Instructions.Length > 0) body["instructions"] = request.Instructions;
        body["input"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt });
        body["store"] = false;
        body["stream"] = true;
        if (efforts.Value(model, Efforts.Effort(request.Name)) is { } effort) body["reasoning"] = new JsonObject { ["effort"] = effort };
        bool withKey;
        lock (gate) withKey = cacheKeys;
        if (withKey) body["prompt_cache_key"] = CacheKey(request);
        var schema = request.Shape.ToSchema();
        _ = schema.Remove("$schema");
        var text = new JsonObject();
        if (asked == Shape.Format) text["format"] = new JsonObject { ["type"] = "json_schema", ["name"] = request.Name, ["schema"] = schema, ["strict"] = true };
        if (verbosities.Value(model, Efforts.Verbosity(request.Name)) is { } verbosity) text["verbosity"] = verbosity;
        if (text.Count > 0) body["text"] = text;
        if (asked == Shape.Tool)
        {
            body["tools"] = new JsonArray(new JsonObject { ["type"] = "function", ["name"] = request.Name, ["parameters"] = schema, ["strict"] = true });
            body["tool_choice"] = new JsonObject { ["type"] = "function", ["name"] = request.Name };
        }
        return body;
    }

    // The prompt cache key: one per job kind, whose requests share their instructions and schema shape, so they are
    // routed to where that prefix is cached.
    public static string CacheKey(StructuredRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return "rwai-" + request.Name;
    }

    // A 400 that refused one of the settings the body carries: remember what the model takes instead (or that the
    // route takes no cache key) and say the request should be asked again.
    private bool Relearn(JsonObject body, ProviderException error)
    {
        if (error.HttpStatus != 400) return false;
        var model = ChatGptAuth.Text(body["model"]);
        foreach (var (memory, sent) in new[] { (efforts, ChatGptAuth.Text((body["reasoning"] as JsonObject)?["effort"])), (verbosities, ChatGptAuth.Text((body["text"] as JsonObject)?["verbosity"])) })
        {
            if (sent.Length == 0 || !memory.Option.RefusedBy(error)) continue;
            var after = memory.Refuse(model, sent, error);
            LogTool.Message($"ChatGPT: {model} refused {memory.Option.Param} {sent} ({error.Message}); asking {(after is null ? "without it" : "with " + after)}");
            return true;
        }
        if (body.ContainsKey("prompt_cache_key") && error.Message.Contains("prompt_cache_key", StringComparison.Ordinal))
        {
            LogTool.Message($"ChatGPT refused a prompt cache key ({error.Message}); asking without one");
            lock (gate) cacheKeys = false;
            return true;
        }
        return false;
    }

    // The reply's text and usage from the event stream. The output items are taken from the stream itself
    // (response.output_item.done in output order, with response.output_text.done and
    // response.function_call_arguments.done as the fallback per item), because on the plan route response.completed
    // can carry an empty output; that event supplies the status and usage.
    private async Task<(string Text, Usage Usage)> StreamAsync(string bearer, JsonObject body, TimeSpan timeout, CancellationToken token)
    {
        var collected = new StreamedOutput();
        JsonObject? completed = null;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(timeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(ChatGptWire.ResponsesUrl)) { Content = OpenAiChat.Body(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Accept.ParseAdd("text/event-stream");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token).ConfigureAwait(false);
            LastHeaders = ChatGptWire.KeptHeaders(response.Headers.Concat(response.Content.Headers));
            if (response.StatusCode != HttpStatusCode.OK)
                throw ErrorFrom((int)response.StatusCode, await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false));
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(bounded.Token).ConfigureAwait(false));
            await foreach (var @event in ChatGptWire.EventsAsync(reader, bounded.Token).ConfigureAwait(false))
            {
                switch (ChatGptAuth.Text(@event["type"]))
                {
                    case "response.completed":
                        completed = @event["response"] as JsonObject ?? [];
                        break;
                    case "response.failed":
                        var failure = (@event["response"] as JsonObject)?["error"] as JsonObject;
                        throw Error(ChatGptAuth.Text(failure?["code"]) is { Length: > 0 } failed ? failed : "unknown_error", ChatGptAuth.Text(failure?["message"]) is { Length: > 0 } why ? why : "response failed", 0);
                    case "response.incomplete":
                        var details = (@event["response"] as JsonObject)?["incomplete_details"] as JsonObject;
                        throw new ProviderException($"reply incomplete: {(ChatGptAuth.Text(details?["reason"]) is { Length: > 0 } reason ? reason : "unknown")}", "incomplete");
                    case "error":
                        throw Error(ChatGptAuth.Text(@event["code"]) is { Length: > 0 } code ? code : "stream_error", ChatGptAuth.Text(@event["message"]) is { Length: > 0 } message ? message : "stream error", 0);
                    default:
                        collected.Take(@event);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            SetLimit(ProviderLimit.Unavailable, $"ChatGPT did not answer within {timeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)}s");
            throw new ProviderException($"ChatGPT did not answer within {timeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)}s", ProviderErrorCodes.Timeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            SetLimit(ProviderLimit.Unavailable, $"network error: {ChatGptAuth.Describe(ex)}");
            throw new ProviderException($"ChatGPT request failed: {ChatGptAuth.Describe(ex)}", ex, "network");
        }
        if (completed is null) throw new ProviderException("stream ended without response.completed", "incomplete");
        SetLimit(ProviderLimit.Ok, "");
        var streamed = collected.Items();
        IReadOnlyList<JsonObject> items = streamed.Count > 0 ? streamed : [.. (completed["output"] as JsonArray)?.OfType<JsonObject>() ?? []];
        DevLog.Provider.Debug($"ChatGPT reply: {items.Count.ToString(CultureInfo.InvariantCulture)} output item(s) [{string.Join(", ", items.Select(item => ChatGptAuth.Text(item["type"])))}], {(streamed.Count > 0 ? "from the stream" : "from response.completed")}");
        return (ChatGptWire.OutputText(items), ChatGptWire.UsageOf(completed));
    }

    // The wait before the next try: the server's Retry-After when the failed response sent one (capped, with a little
    // jitter so parallel jobs spread out), else jittered exponential backoff.
    private TimeSpan Backoff(int attempt)
    {
        if (ChatGptWire.RetryAfter(LastHeaders, now()) is { } after)
            return TimeSpan.FromSeconds(Math.Min(after.TotalSeconds, RetryAfterCap.TotalSeconds) + Jitter());
        var ceiling = Math.Min(BackoffCap.TotalSeconds, BackoffBase.TotalSeconds * Math.Pow(2, attempt - 1));
        return TimeSpan.FromSeconds((ceiling / 2) + (Jitter() * ceiling / 2));
    }

    // A share in [0, 1) that spreads parallel jobs' waits.
    private static double Jitter() => RandomNumberGenerator.GetInt32(1000) / 1000.0;

    private ProviderException ErrorFrom(int httpStatus, string body)
    {
        var (code, message) = ChatGptWire.ErrorOf(body, httpStatus);
        return Error(code, message, httpStatus);
    }

    private ProviderException Error(string code, string message, int httpStatus)
    {
        if (string.Equals(code, ChatGptWire.UsageLimitCode, StringComparison.Ordinal)) SetLimit(ProviderLimit.PlanCap, message);
        else if (ChatGptWire.GrantCodes.Contains(code)) NoteError($"ChatGPT's permission for this app does not cover the request ({code}): {message}");
        else if (httpStatus is 401 or 403 && code.Length == 0) NoteError($"ChatGPT refused the request ({httpStatus.ToString(CultureInfo.InvariantCulture)}): {message}");
        else NoteError($"{(code.Length > 0 ? code : httpStatus.ToString(CultureInfo.InvariantCulture))}: {message}");
        return new ProviderException($"ChatGPT: {(code.Length > 0 ? code : httpStatus.ToString(CultureInfo.InvariantCulture))} {message}".Trim(), code, httpStatus);
    }
}
