using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using AICore.Diagnostics;

namespace AICore.Providers;

// What the settings UI asks of Claude Code on this machine: the account record from the probe, the install of the
// official release and its progress, the CLI's own sign-in (started hidden, polled, cancelled), the managed copy's
// sign-out and its removal. Every call works whichever provider answers the jobs: the copy is files on disk.
public interface IClaudeCodeAccount
{
    ProviderStatus Status { get; }

    Task<ProviderAccountWire> AccountAsync(CancellationToken token);

    // Update true fetches the newest stable release over the installed one; false installs only when nothing is there.
    Task<ProviderInstallStatusResult> InstallAsync(bool update, CancellationToken token);

    Task<ProviderInstallStatusResult> InstallStatusAsync(CancellationToken token);

    Task<ProviderLoginResult> LoginAsync(CancellationToken token);

    Task<ProviderLoginStatusResult> LoginStatusAsync(string loginId, CancellationToken token);

    Task LoginCancelAsync(string loginId, CancellationToken token);

    Task<ProviderLogoutResult> LogoutAsync(CancellationToken token);

    Task<ProviderUninstallResult> UninstallAsync(CancellationToken token);
}

// Claude Code on the player's own login: the claude program they installed and signed in to themselves, or the
// official release installed for them under RWAI/bin/claude/, driven one request at a time as claude -p. Anthropic
// permits a third-party app to draw on a Claude subscription only through Claude Code itself, unmodified, with the
// player signed in through Anthropic's own flow, so this provider keeps these invariants: it never reads, copies or
// stores the CLI's credentials (what it knows of the account is claude auth status's own answer); it never sets
// CLAUDE_CODE_OAUTH_TOKEN, an API key or any ANTHROPIC_*/CLAUDE_* variable but CLAUDE_CONFIG_DIR for the managed copy
// (ClaudeCodeEnvironment); it never spoofs a User-Agent or speaks to an Anthropic endpoint itself; it never passes
// --bare; it answers only on a Claude plan (any other sign-in is reported as needing one and sent nothing). One request
// is one process (ClaudeCodeCommand) with the prompt on stdin in an empty working directory under RWAI/; a timed-out
// or cancelled one is asked to stop and killed after a grace, so a token refresh is not cut in the middle.
public sealed class ClaudeCodeProvider : IProvider, IClaudeCodeAccount, IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(180);
    // the one retry after a busy refresh lock: a jittered wait in this range, taken only when the retry still has
    // RefreshRetryMinimum of the request's own timeout left to run in
    public static readonly TimeSpan RefreshWaitMinimum = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RefreshWaitMaximum = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan RefreshRetryMinimum = TimeSpan.FromSeconds(15);
    private const string LoginPending = "pending";
    private const string LoginDone = "done";
    private const string LoginFailed = "failed";
    private const string LoginCancelled = "cancelled";

    private readonly RuntimeLayout layout;
    private readonly IProcessRunner runner;
    private readonly HttpClient http;
    private readonly IReadOnlyDictionary<string, string> environment;
    private readonly Func<CancellationToken, Task<ClaudeProbe>> probeMachine;
    private readonly string workingDirectory;
    private readonly Lock gate = new();
    // one probe at a time, so an uninstall never deletes the copy under a probe that is running it
    private readonly SemaphoreSlim probing = new(1, 1);
    private readonly HashSet<string> refused = new(StringComparer.Ordinal);
    // the claude -p runs in progress, which an uninstall cancels; removing holds new ones off meanwhile
    private readonly HashSet<Flight> flights = [];
    private ClaudeProbe? probe;
    private ProviderStatus status;
    private ClaudeCodeInstaller? installer;
    private PendingLogin? login;
    private bool removing;

    public ClaudeCodeProvider(RuntimeLayout layout, IProcessRunner runner, HttpClient http, IReadOnlyDictionary<string, string>? environment = null, Func<CancellationToken, Task<ClaudeProbe>>? probe = null, ClaudeCodeInstaller? installer = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(http);
        this.layout = layout;
        this.runner = runner;
        this.http = http;
        this.environment = environment ?? ClaudeCodeEnvironment.Parent();
        this.installer = installer;
        workingDirectory = ClaudeCodeManaged.WorkingDirectory(layout);
        var discovery = new ClaudeCodeDiscovery(runner, this.environment, layout);
        probeMachine = probe ?? (token => discovery.ProbeAsync(Now(), token));
        status = new ProviderStatus(Name, false, "", "", TierModels: ClaudeTiers.Table());
    }

    public string Name => ModelProviders.WireName(ModelProvider.ClaudeCode);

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

    // The wait before the one retry after a busy refresh lock; tests pin it.
    internal Func<TimeSpan> RefreshWait { get; init; } = () => RefreshWaitMinimum + TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32((int)(RefreshWaitMaximum - RefreshWaitMinimum).TotalMilliseconds + 1));

    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    // How long a stopped request may finish what it holds before it is killed.
    internal TimeSpan Grace { get; init; } = ProcessRunning.DefaultGrace;

    // The last look at the machine, or null before the first and after a sign-in was asked for.
    public ClaudeProbe? Probe
    {
        get
        {
            lock (gate) return probe;
        }
    }

    // The aliases the plan refused this session; their tiers step down.
    public IReadOnlyCollection<string> Refused
    {
        get
        {
            lock (gate) return [.. refused];
        }
    }

    // --- lifecycle --------------------------------------------------------------------------------------------

    // Probes the machine and, while the run can be stopped, looks again every ProbeTtl until it is ready: the player
    // may install or sign in meanwhile.
    public async Task StartAsync(CancellationToken token)
    {
        _ = Directory.CreateDirectory(workingDirectory);
        await RefreshAsync().ConfigureAwait(false);
        var seen = Probe!;
        if (seen.Installation.Installed) LogTool.Message($"Claude Code {seen.Installation.Version} at {seen.Installation.Path}, {DescribeAuth(seen.Auth)}");
        else LogTool.Warning($"Claude Code not found: {seen.Installation.Detail}");
        if (token.CanBeCanceled) _ = WatchAsync(token);
    }

    private async Task WatchAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(ClaudeCodeDiscovery.ProbeTtl, token).ConfigureAwait(false);
                var seen = Probe;
                if (!Status.Ready && (seen is null || seen.Stale(Now()))) await RefreshAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // the run stopped
        }
    }

    public async Task RefreshAsync()
    {
        await probing.WaitAsync().ConfigureAwait(false);
        ClaudeProbe seen;
        try
        {
            seen = await probeMachine(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _ = probing.Release();
        }
        lock (gate) probe = seen;
        Publish();
    }

    private static string DescribeAuth(ClaudeAuthStatus auth)
    {
        if (!auth.LoggedIn) return "not signed in";
        var plan = auth.Subscription.Length > 0 ? $" ({auth.Subscription})" : "";
        return $"signed in through {auth.Method}{plan} as {(auth.Account.Length > 0 ? auth.Account : "?")}";
    }

    // The status as the probe reads: a missing install is Unavailable with its detail; an installed one is ready
    // when signed in with a plan and asks for a sign-in otherwise, keeping a limit a request found.
    private void Publish()
    {
        ProviderStatus published;
        lock (gate)
        {
            var seen = probe;
            if (seen is null) return;
            var install = seen.Installation;
            status = !install.Installed
                ? status with { Ready = false, Account = "", NeedsLogin = false, Limit = ProviderLimit.Unavailable, LimitDetail = install.Detail, LastError = install.Detail }
                : status with
                {
                    Ready = seen.Ready,
                    Account = seen.Auth.Label,
                    NeedsLogin = !seen.Auth.OnSubscription,
                    Limit = status.Limit == ProviderLimit.Unavailable ? ProviderLimit.Ok : status.Limit,
                    LimitDetail = status.Limit == ProviderLimit.Unavailable ? "" : status.LimitDetail,
                    LastError = seen.Auth.Problem,
                };
            published = status;
        }
        StatusChanged?.Invoke(published);
    }

    private void Set(Func<ProviderStatus, ProviderStatus> change)
    {
        ProviderStatus changed;
        lock (gate)
        {
            status = change(status);
            changed = status;
        }
        StatusChanged?.Invoke(changed);
    }

    // --- inference --------------------------------------------------------------------------------------------

    public async Task<StructuredReply> CompleteAsync(StructuredRequest request, string prompt, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(prompt);
        ClaudeProbe? seen;
        bool held;
        lock (gate)
        {
            seen = probe;
            held = removing;
        }
        if (held || seen is null || !seen.Installation.Installed) throw new ProviderException("Claude Code is not installed", ProviderErrorCodes.NotInstalled);
        if (!seen.Auth.LoggedIn) throw new ProviderException("Claude Code is not signed in", ProviderErrorCodes.SignedOut);
        if (!seen.Auth.OnSubscription) throw new ProviderException(ClaudeAuthStatus.OffPlanDetail, ProviderErrorCodes.NotOnPlan);
        return await AskAsync(request, prompt, token).ConfigureAwait(false);
    }

    // The alias this request runs under: its job's tier, stepped down past any alias the plan refused.
    public string ModelFor(StructuredRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Tiers.ModelFor(Status.TierModels ?? [], request.Name);
    }

    // The alias one tier down that the CLI falls back to within the run; none for the fastest tier.
    public string FallbackFor(StructuredRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Tiers.FallbackFor(Status.TierModels ?? [], request.Name);
    }

    // Takes an alias the plan refused out of the tier table (a job running beside this one may have done so already);
    // false when nothing lower is left to try.
    private bool SetAside(string alias)
    {
        if (string.Equals(alias, ClaudeTiers.Aliases[Tier.Fast].Alias, StringComparison.Ordinal)) return false;
        bool added;
        lock (gate) added = refused.Add(alias);
        if (added)
        {
            Set(s => s with { TierModels = ClaudeTiers.Table(Refused) });
            LogTool.Warning($"Claude Code refused the {alias} model on this plan; its jobs step down to the next model");
        }
        return true;
    }

    // One answer; a busy refresh lock is waited out once (10 to 30 s, jittered) inside the request's own timeout,
    // since another Claude Code process finishing its refresh is what clears it, and a model the plan refuses is
    // asked again at once on the alias below it.
    private async Task<StructuredReply> AskAsync(StructuredRequest request, string prompt, CancellationToken token)
    {
        var timeout = request.Timeout > TimeSpan.Zero ? request.Timeout : DefaultTimeout;
        var deadline = Now() + timeout;
        var waited = false;
        while (true)
        {
            try
            {
                return await AskOnceAsync(request, prompt, timeout, token).ConfigureAwait(false);
            }
            catch (ProviderException error) when (string.Equals(error.Code, ClaudeOutcomes.Code(ClaudeOutcome.ModelRefused), StringComparison.Ordinal) && SetAside(ModelFor(request)))
            {
                timeout = Max(deadline - Now(), TimeSpan.FromSeconds(1));
            }
            catch (ProviderException error) when (!waited && string.Equals(error.Code, ClaudeOutcomes.Code(ClaudeOutcome.RefreshBusy), StringComparison.Ordinal))
            {
                var wait = RefreshWait();
                var left = deadline - Now() - wait;
                if (left < RefreshRetryMinimum) throw;
                LogTool.Message($"Claude Code's login refresh is busy in another process; asking again in {wait.TotalSeconds:0}s");
                await Delay(wait, token).ConfigureAwait(false);
                waited = true;
                timeout = left;
            }
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private async Task<StructuredReply> AskOnceAsync(StructuredRequest request, string prompt, TimeSpan timeout, CancellationToken token)
    {
        var seen = Probe ?? throw new ProviderException("Claude Code is not installed", ProviderErrorCodes.NotInstalled);
        var model = ModelFor(request);
        var arguments = ClaudeCodeCommand.Build(request, model, FallbackFor(request));
        var spec = new ProcessSpec(seen.Installation.Path, arguments, seen.Installation.Environment(environment), workingDirectory, Stdin: prompt);
        using var span = DevLog.Provider.Method($"{request.Name} {model}");
        var clock = Stopwatch.StartNew();
        var done = await RunAsync(spec, timeout, token).ConfigureAwait(false);
        ClaudeEnvelope envelope;
        try
        {
            envelope = ClaudeEnvelope.Parse(done.Stdout);
        }
        catch (ProviderException)
        {
            var text = ClaudeCodeDiscovery.Clip(done.Stderr.Trim().Length > 0 ? done.Stderr.Trim() : done.Stdout.Trim(), 300);
            var kind = ClaudeOutcomes.Classify(text, null);
            var message = $"claude exited {done.ExitCode}: {text}";
            Apply(kind, message);
            throw Failed(span, new ProviderException(message, ClaudeOutcomes.Code(kind)));
        }
        var usage = envelope.Usage;
        DevLog.Provider.Debug($"claude {request.Name} on {envelope.Model} at --effort {ClaudeCodeCommand.EffortFor(request.Name)}: {envelope.Subtype} in {clock.Elapsed.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture)} s (api {envelope.ApiMs} ms, {envelope.NumTurns} turns), tokens in {usage.InputTokens ?? 0} (cached {usage.CachedTokens ?? 0}) out {usage.OutputTokens ?? 0}");
        Set(s => s.Counting(usage) with { Model = envelope.Model.Length > 0 ? envelope.Model : s.Model });
        if (envelope.IsError || !string.Equals(envelope.Subtype, "success", StringComparison.Ordinal))
        {
            var text = envelope.Errors.Count > 0 ? string.Join(' ', envelope.Errors) : envelope.Result;
            var kind = ClaudeOutcomes.Classify(text, envelope.ApiErrorStatus);
            var message = $"claude {envelope.Subtype}: {ClaudeCodeDiscovery.Clip(text, 300)}".Trim();
            Apply(kind, message);
            var code = kind is ClaudeOutcome.RefreshBusy or ClaudeOutcome.ModelRefused ? ClaudeOutcomes.Code(kind) : envelope.Subtype.Length > 0 ? envelope.Subtype : ClaudeOutcomes.Code(kind);
            throw Failed(span, new ProviderException(message, code, envelope.ApiErrorStatus ?? 0));
        }
        Set(s => s with { Limit = ProviderLimit.Ok, LimitDetail = "", LastError = "" });
        return span.Return(new StructuredReply(envelope.Text, usage, envelope.Model));
    }

    // Runs one claude -p, kept in flights so an uninstall can stop it; a stop by the uninstall (the caller itself
    // not cancelled) fails as not_installed.
    private async Task<ProcessResult> RunAsync(ProcessSpec spec, TimeSpan timeout, CancellationToken token)
    {
        using var flight = new Flight();
        lock (gate) _ = flights.Add(flight);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, flight.Stop.Token);
        try
        {
            return await runner.RunAsync(spec, timeout, Grace, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new ProviderException("Claude Code was uninstalled while it answered", ProviderErrorCodes.NotInstalled);
        }
        catch (TimeoutException error)
        {
            var message = $"claude did not answer within {timeout.TotalSeconds:0}s";
            NoteError(message);
            throw new ProviderException(message, error, ProviderErrorCodes.Timeout);
        }
        catch (Exception error) when (ProcessRunning.IsStartFailure(error))
        {
            var message = $"could not run {spec.FileName}: {error.Message}";
            Fail(ProviderLimit.Unavailable, message);
            throw new ProviderException(message, error, ProviderErrorCodes.Unavailable);
        }
        finally
        {
            lock (gate) _ = flights.Remove(flight);
            flight.Ended.TrySetResult();
        }
    }

    private static ProviderException Failed(TraceSpan span, ProviderException error)
    {
        _ = span.Fail(error);
        return error;
    }

    private void Apply(ClaudeOutcome kind, string message)
    {
        switch (kind)
        {
            case ClaudeOutcome.Limit:
                Fail(ProviderLimit.PlanCap, message);
                break;
            case ClaudeOutcome.Login:
                LogTool.Warning($"Claude Code: {message}");
                lock (gate) probe = null;
                Set(s => s with { Ready = false, NeedsLogin = true, LastError = message });
                break;
            case ClaudeOutcome.Unavailable:
                Fail(ProviderLimit.Unavailable, message);
                break;
            default:
                // a busy refresh lock lands here too: the login is fine, so readiness and the probe stay as they are
                NoteError(message);
                break;
        }
    }

    private void Fail(ProviderLimit limit, string message)
    {
        LogTool.Warning($"Claude Code: {message}");
        Set(s => s with { Limit = limit, LimitDetail = message, LastError = message });
    }

    private void NoteError(string message)
    {
        LogTool.Warning($"Claude Code: {message}");
        Set(s => s with { LastError = message });
    }

    // --- the account: install, sign in, sign out, uninstall -------------------------------------------------------

    public async Task<ProviderAccountWire> AccountAsync(CancellationToken token)
    {
        var seen = Probe;
        if (seen is null || seen.Stale(Now()))
        {
            await RefreshAsync().ConfigureAwait(false);
            seen = Probe!;
        }
        return seen.Account(Name);
    }

    private ClaudeCodeInstaller Installer()
    {
        lock (gate) return installer ??= new ClaudeCodeInstaller(layout, http);
    }

    // Begins installing the official release under RWAI/bin/claude/ (or, with update, the stable channel's newest
    // version over the copy there); the mod polls InstallStatusAsync. An install that is running is left to finish.
    public Task<ProviderInstallStatusResult> InstallAsync(bool update, CancellationToken token)
    {
        var worker = Installer();
        worker.Installed = () =>
        {
            lock (gate) probe = null;
            _ = RefreshAsync();
        };
        _ = worker.Start(ClaudeCodeInstaller.DefaultChannel, update);
        // the status is said again, so whoever watches the run sees the install begin
        Set(s => s);
        return Task.FromResult(worker.Status.ToWire());
    }

    public Task<ProviderInstallStatusResult> InstallStatusAsync(CancellationToken token) => Task.FromResult(Installer().Status.ToWire());

    // Starts claude auth login hidden and returns the login id and the page for the browser; one sign-in runs at a
    // time. The child finishes on the browser's return to its own loopback listener.
    public async Task<ProviderLoginResult> LoginAsync(CancellationToken token)
    {
        lock (gate)
        {
            if (login is { State: LoginPending } running) return new ProviderLoginResult(running.Id, running.Login.Page);
        }
        await RefreshAsync().ConfigureAwait(false);
        var install = Probe!.Installation;
        if (!install.Installed) throw new ProviderException("Claude Code is not installed", ProviderErrorCodes.NotInstalled);
#pragma warning disable CA2000 // the pending sign-in owns the child and disposes it when cancelled or replaced
        var pending = new PendingLogin(RandomNumberGenerator.GetHexString(16, lowercase: true), new ClaudeCodeLogin(runner, install.Path, install.Environment(environment), ClaudeCodeManaged.LoginDirectory(layout)));
#pragma warning restore CA2000
        string url;
        try
        {
            url = await pending.Login.StartAsync(token).ConfigureAwait(false);
        }
        catch (Exception error) when (ProcessRunning.IsStartFailure(error))
        {
            pending.Login.Dispose();
            throw new ProviderException($"could not start Claude Code's sign-in: {error.Message}", error, ProviderErrorCodes.Unavailable);
        }
        lock (gate) login = pending;
        pending.Finished = FinishLoginAsync(pending);
        LogTool.Message($"Claude Code sign-in started ({(url.Length > 0 ? "page handed over" : "no page handed over")})");
        return new ProviderLoginResult(pending.Id, url);
    }

    private async Task FinishLoginAsync(PendingLogin pending)
    {
        var code = await pending.Login.WaitAsync().ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
        var seen = Probe!;
        lock (gate)
        {
            if (string.Equals(pending.State, LoginCancelled, StringComparison.Ordinal)) return;
            if (code == 0 && seen.Auth.OnSubscription)
            {
                pending.State = LoginDone;
            }
            else
            {
                pending.State = LoginFailed;
                var reason = code == ClaudeCodeLogin.TimedOutExitCode ? "the sign-in timed out"
                    : code == 0 && seen.Auth.LoggedIn ? ClaudeAuthStatus.OffPlanDetail
                    : $"claude auth login exited {code}";
                var printed = pending.Login.Failure();
                pending.Error = printed.Length > 0 ? $"{reason}: {printed}" : reason;
            }
        }
        if (string.Equals(pending.State, LoginDone, StringComparison.Ordinal)) LogTool.Message($"Claude Code signed in: {DescribeAuth(seen.Auth)}");
        else LogTool.Warning($"Claude Code sign-in failed: {pending.Error}");
    }

    public Task<ProviderLoginStatusResult> LoginStatusAsync(string loginId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(loginId);
        lock (gate)
        {
            if (login is not { } pending || !string.Equals(pending.Id, loginId, StringComparison.Ordinal))
                throw new ProviderException("no such sign-in", ProviderErrorCodes.UnknownLogin);
            return Task.FromResult(new ProviderLoginStatusResult(pending.State, pending.Error, status.ToWire(), 1, pending.Login.Page));
        }
    }

    public async Task LoginCancelAsync(string loginId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(loginId);
        bool mine;
        lock (gate) mine = login is { } pending && string.Equals(pending.Id, loginId, StringComparison.Ordinal);
        if (mine) await CancelLoginAsync().ConfigureAwait(false);
    }

    private async Task CancelLoginAsync()
    {
        PendingLogin? pending;
        lock (gate)
        {
            pending = login;
            login = null;
            if (pending is { State: LoginPending }) pending.State = LoginCancelled;
        }
        if (pending is null) return;
        await pending.Login.CancelAsync().ConfigureAwait(false);
        if (pending.Finished is { } finished)
        {
            try
            {
                await finished.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
            {
                // the child is gone either way
            }
        }
        pending.Login.Dispose();
    }

    // Signs the managed copy out through the CLI's own claude auth logout. The player's own install is theirs to
    // sign out of; asking for that is refused.
    public async Task<ProviderLogoutResult> LogoutAsync(CancellationToken token)
    {
        await CancelLoginAsync().ConfigureAwait(false);
        var install = Probe?.Installation ?? new ClaudeInstallation();
        if (!install.Managed) throw new ProviderException("the player's own Claude Code is signed out from Claude Code itself", ProviderErrorCodes.NotManaged);
        ProcessResult done;
        try
        {
            done = await runner.RunAsync(new ProcessSpec(install.Path, ["auth", "logout"], install.Environment(environment)), ClaudeCodeDiscovery.ProbeTimeout, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException || ProcessRunning.IsStartFailure(error))
        {
            throw new ProviderException($"claude auth logout failed: {error.Message}", error, ProviderErrorCodes.Unavailable);
        }
        await RefreshAsync().ConfigureAwait(false);
        return new ProviderLogoutResult(done.ExitCode == 0);
    }

    // Removes the copy under RWAI/bin/claude/ with its login (ClaudeCodeManaged.RemoveAsync). Whatever of it runs is
    // stopped first, so no file is held open (Windows locks a running program): the sign-in child, an install in
    // progress, and every claude -p request, which is cancelled (SIGTERM, then a kill after the grace) and fails as
    // not_installed; new requests fail the same way until the removal is done. The probe is taken again afterwards,
    // so the status and the record say what is left (the player's own install, or nothing).
    public async Task<ProviderUninstallResult> UninstallAsync(CancellationToken token)
    {
        lock (gate) removing = true;
        bool signedOut;
        try
        {
            await CancelLoginAsync().ConfigureAwait(false);
            ClaudeCodeInstaller? worker;
            Flight[] running;
            lock (gate)
            {
                worker = installer;
                running = [.. flights];
            }
            if (worker is not null) await worker.CancelAsync().ConfigureAwait(false);
            foreach (var flight in running) await flight.Stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(running.Select(flight => flight.Ended.Task)).ConfigureAwait(false);
            await probing.WaitAsync(token).ConfigureAwait(false);
            try
            {
                signedOut = await ClaudeCodeManaged.RemoveAsync(layout, runner, environment, wait => Delay(wait, CancellationToken.None)).ConfigureAwait(false);
            }
            finally
            {
                _ = probing.Release();
            }
        }
        finally
        {
            lock (gate)
            {
                removing = false;
                probe = null;
            }
            await RefreshAsync().ConfigureAwait(false);
        }
        return new ProviderUninstallResult(signedOut, Probe!.Account(Name));
    }

    public void Dispose()
    {
        probing.Dispose();
        installer?.Dispose();
    }

    private sealed class Flight : IDisposable
    {
        public CancellationTokenSource Stop { get; } = new();

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => Stop.Dispose();
    }

    // One sign-in as the mod sees it: the CLI's own login child and what came of it.
    private sealed class PendingLogin(string id, ClaudeCodeLogin login)
    {
        public string Id { get; } = id;

        public ClaudeCodeLogin Login { get; } = login;

        public Task? Finished { get; set; }

        public string State { get; set; } = LoginPending;

        public string Error { get; set; } = "";
    }
}
