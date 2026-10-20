using UnityEngine;
using Verse;

namespace AICore;

// What the settings UI knows about Claude Code on this machine and what it drives there. Every hello reports the
// server's probe of it (whether a copy runs and at what version, whether it is the player's own or the one the
// server installed, how it is signed in, whether the Steam sandbox hides the player's own) and the Claude Code
// server's heartbeat reports the live status (ready, a usage limit, the last error); the last of those stays known
// across provider switches and while the server is stopped. Setting up is one request that the Claude Code server
// carries out once it is up: install the official release when no copy runs (provider_install, polled), then sign
// in through Claude Code's own login, which the server runs hidden and whose page the mod opens in the browser
// (provider_login, polled like ChatGPT's). Signing out is the managed copy's own claude auth logout; uninstalling
// removes the managed copy and its sign-in (provider_uninstall), which any provider's server does, since the copy is
// files on disk. Everything runs on the thread pool against the server; the strip and the card read the fields each
// frame under the lock.
public sealed class ClaudeCodeAccount(Func<IProviderServer?> server, Action<string>? openUrl = null)
{
    public const string WireName = "claude_cli";

    // The sign-in method the CLI reports for a Claude subscription, the only one RimWorldAI uses; the others
    // (api_key and the rest) bill elsewhere, so the server treats them as not signed in.
    public const string SubscriptionMethod = "claude.ai";

    // The method the CLI reports when nothing is signed in.
    public const string NoMethod = "none";

    // Where a subscriber sees the plan's usage.
    public const string UsagePage = "https://claude.ai/settings/usage";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PendingGrace = TimeSpan.FromSeconds(3);
    private readonly Func<IProviderServer?> server = server;
    private readonly Action<string> openUrl = openUrl ?? (url => _ = GameThread.Perform(() => Application.OpenURL(url)));
    private readonly Lock gate = new();
    private Request pending;
    private DateTime pendingSince;
    // Each run gets a number; a run stops once a newer one or a cancel moved it on.
    private int attempt;
    private string? loginId;

    private enum Request
    {
        None,
        Setup,
        Update,
        SignOut,
        Uninstall,
    }

    public enum State
    {
        NotInstalled,
        // the launcher exists in the player's home but the server, inside the Steam snap, cannot run it
        OutsideSandbox,
        NotSignedIn,
        SignedIn,
        Limited,
    }

    // What the account is doing: waiting for the server to come up, installing, waiting for the browser,
    // uninstalling, or stopped on a failure that Error describes.
    public enum Phase
    {
        Idle,
        Starting,
        Installing,
        SigningIn,
        Uninstalling,
        Failed,
    }

    // What a failure stopped, which words the row and the Details notice.
    public enum Operation
    {
        SignIn,
        Install,
        Uninstall,
    }

    // What setting up still has to do from a state.
    public enum SetupStep
    {
        None,
        Install,
        SignIn,
    }

    // How often a running install or sign-in is polled; tests shorten it.
    internal TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    public bool Installed { get; private set; }

    public string Version { get; private set; } = "";

    public bool Sandboxed { get; private set; }

    // The copy that answers is the one the server installed; only that one is signed out from here.
    public bool Managed { get; private set; }

    public bool SignedIn { get; private set; }

    // How the CLI is signed in, as it names it: claude.ai, oauth_token, api_key, api_key_helper, third_party, none.
    public string Method { get; private set; } = "";

    // The email on a claude.ai login, else the method's name.
    public string AccountName { get; private set; } = "";

    // The probe's or the live status's words about what is wrong, for the Details notice.
    public string Detail { get; private set; } = "";

    public string Limit { get; private set; } = "ok";

    public bool Limited => !string.Equals(Limit, "ok", StringComparison.Ordinal);

    public bool OnSubscription => SignedIn && string.Equals(Method, SubscriptionMethod, StringComparison.Ordinal);

    // Claude Code is signed in, but not with a Claude plan (an API key, a token, a third-party provider): the
    // account is NotSignedIn, and signing in with the plan is the way out.
    public bool SignedInOffPlan
    {
        get
        {
            lock (gate) return Installed && !SignedIn && Method.Length > 0 && !string.Equals(Method, NoMethod, StringComparison.Ordinal) && !string.Equals(Method, SubscriptionMethod, StringComparison.Ordinal);
        }
    }

    public Phase Activity { get; private set; }

    // The running install's download, while Installing.
    public int InstallPercent { get; private set; }

    // What the last failure stopped (the sign-in also stands for the sign-out).
    public Operation FailedOperation { get; private set; }

    // A request asked for before its server was up: Pump begins it once it is.
    public bool Pending => pending != Request.None;

    public bool Busy => Activity is Phase.Starting or Phase.Installing or Phase.SigningIn or Phase.Uninstalling;

    // The one state the row draws, from what is known.
    public State Current
    {
        get
        {
            lock (gate)
            {
                if (!Installed) return Sandboxed ? State.OutsideSandbox : State.NotInstalled;
                if (!SignedIn) return State.NotSignedIn;
                return Limited ? State.Limited : State.SignedIn;
            }
        }
    }

    public static SetupStep NextStep(State state) => state switch
    {
        State.NotInstalled or State.OutsideSandbox => SetupStep.Install,
        State.NotSignedIn => SetupStep.SignIn,
        _ => SetupStep.None,
    };

    // The Claude Code server's live status, or null while the server up is not that one.
    public ProviderStatusWire? Live => server() is { IsConnected: true, Provider: { Name: WireName } status } ? status : null;

    // The aliases the server offers for the picker, fetched from the Claude Code server when it is up.
    public IReadOnlyList<ProviderModelWire>? Models { get; private set; }

    // What went wrong with the last request to the server, for the Details notice.
    public string Error { get; private set; } = "";

    // Install when no copy runs, then sign in when not signed in; begins once the Claude Code server is up.
    public void RequestSetup() => Ask(Request.Setup);

    // Fetch the newest stable release over the managed copy.
    public void RequestUpdate() => Ask(Request.Update);

    // Sign the managed copy out through its own claude auth logout.
    public void RequestSignOut() => Ask(Request.SignOut);

    // Remove the managed copy and its sign-in; begins once any server is up, whatever provider it runs.
    public void RequestUninstall() => Ask(Request.Uninstall);

    private void Ask(Request request)
    {
        lock (gate)
        {
            if (Busy && Activity != Phase.Starting) return;
            pending = request;
            pendingSince = DateTime.UtcNow;
            Activity = Phase.Starting;
            Error = "";
        }
    }

    // Called each frame by whoever draws the account: a pending request begins when its server is up (the Claude
    // Code server, or any for an uninstall), and is dropped when the runtime has come to rest without one (after a
    // short grace for the start to be queued).
    public void Pump(RuntimeState state)
    {
        Request begin;
        int mine;
        lock (gate)
        {
            if (pending == Request.None) return;
            var up = pending == Request.Uninstall ? server() is { IsConnected: true } : Live is not null;
            if (!up)
            {
                if (state is RuntimeState.Disabled or RuntimeState.Faulted && DateTime.UtcNow - pendingSince > PendingGrace)
                {
                    Fail(pending == Request.Uninstall ? Operation.Uninstall : Operation.SignIn, "RWAI_ProviderServerNotRunning".Translate());
                    pending = Request.None;
                }
                return;
            }
            begin = pending;
            pending = Request.None;
            mine = ++attempt;
        }
        _ = Task.Run(() => RunAsync(begin, mine), CancellationToken.None);
    }

    // Stop waiting: a pending request is dropped and a sign-in in the browser is cancelled on the server. An install
    // that is downloading finishes on the server; the account stops following it.
    public void Cancel()
    {
        string? id;
        lock (gate)
        {
            pending = Request.None;
            if (!Busy) return;
            id = loginId;
            attempt++;
            loginId = null;
            Activity = Phase.Idle;
            Error = "";
        }
        if (id is not null)
            _ = Task.Run(async () => await Attempt(s => s.ProviderLoginCancelAsync(id, Token())).ConfigureAwait(false), CancellationToken.None);
    }

    public void RefreshModels()
    {
        _ = Task.Run(async () =>
        {
            var models = await Attempt(s => s.ProviderModelsAsync(Token())).ConfigureAwait(false);
            if (models is null) return;
            lock (gate) Models = models.Models;
        }, CancellationToken.None);
    }

    // The settings page is being left; the list is fetched again next time. A running setup keeps going.
    public void Forget()
    {
        lock (gate) Models = null;
    }

    // The notice behind Show details: the limit's words when a limit stops requests, the failed step's otherwise.
    public static void ShowError(ClaudeCodeAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Activity == Phase.Failed)
        {
            if (account.FailedOperation == Operation.Install)
                ErrorNotice.Show("RWAI_ClaudeInstallFailedTitle".Translate(), "RWAI_ClaudeInstallFailedReason".Translate(), account.Error);
            else if (account.FailedOperation == Operation.Uninstall)
                ErrorNotice.Show("RWAI_ClaudeUninstallFailedTitle".Translate(), "RWAI_ClaudeUninstallFailedReason".Translate(), account.Error);
            else
                ErrorNotice.Show("RWAI_SignInFailedTitle".Translate(), "RWAI_ClaudeSignInFailedReason".Translate(), account.Error);
        }
        else if (account.Limited)
        {
            ErrorNotice.Show("RWAI_ProviderLimited".Translate(), "RWAI_ClaudeLimitReason".Translate(), account.Detail);
        }
        else
        {
            ErrorNotice.Show("RWAI_ClaudeUnreachableTitle".Translate(), "RWAI_ClaudeUnreachableReason".Translate(), account.Detail);
        }
    }

    private async Task RunAsync(Request request, int mine)
    {
        if (request == Request.SignOut)
        {
            await SignOutAsync(mine).ConfigureAwait(false);
            return;
        }
        if (request == Request.Uninstall)
        {
            await UninstallAsync(mine).ConfigureAwait(false);
            return;
        }
        if (request == Request.Update || NextStep(Current) == SetupStep.Install)
        {
            if (!await InstallAsync(mine, request == Request.Update).ConfigureAwait(false)) return;
            // the server probes again after an install; the record says whether the new copy is signed in
            await ReadRecordAsync().ConfigureAwait(false);
        }
        if (request == Request.Setup && NextStep(Current) == SetupStep.SignIn)
        {
            await SignInAsync(mine).ConfigureAwait(false);
            return;
        }
        lock (gate)
        {
            if (mine == attempt) Activity = Phase.Idle;
        }
    }

    // Start the install and follow it to the end; false when it failed or was left.
    private async Task<bool> InstallAsync(int mine, bool update)
    {
        lock (gate)
        {
            if (mine != attempt) return false;
            Activity = Phase.Installing;
            InstallPercent = 0;
        }
        var status = await Attempt(s => s.ProviderInstallAsync(update, Token())).ConfigureAwait(false);
        while (true)
        {
            lock (gate)
            {
                if (mine != attempt) return false;
                if (status is null)
                {
                    Fail(Operation.Install, Error);
                    return false;
                }
                InstallPercent = status.Percent;
                if (string.Equals(status.State, "done", StringComparison.Ordinal))
                {
                    Installed = true;
                    Managed = true;
                    Sandboxed = false;
                    Version = status.Version;
                    return true;
                }
                if (string.Equals(status.State, "failed", StringComparison.Ordinal))
                {
                    Fail(Operation.Install, status.Error);
                    return false;
                }
            }
            await Task.Delay(PollInterval / 2, CancellationToken.None).ConfigureAwait(false);
            status = await Attempt(s => s.ProviderInstallStatusAsync(Token())).ConfigureAwait(false);
        }
    }

    // Claude Code's own login, run hidden by the server: open the page it hands over and poll until the browser came
    // back to the CLI, the CLI gave up, or the player cancelled.
    private async Task SignInAsync(int mine)
    {
        lock (gate)
        {
            if (mine != attempt) return;
            Activity = Phase.SigningIn;
        }
        var started = await Attempt(s => s.ProviderLoginAsync(Token())).ConfigureAwait(false);
        lock (gate)
        {
            if (mine != attempt) return;
            if (started is null)
            {
                Fail(Operation.SignIn, Error);
                return;
            }
            loginId = started.LoginId;
        }
        // an empty page means the CLI opened the browser itself
        if (started.BrowserLink.Length > 0) openUrl(started.BrowserLink);
        while (true)
        {
            await Task.Delay(PollInterval, CancellationToken.None).ConfigureAwait(false);
            lock (gate)
            {
                if (mine != attempt) return;
            }
            var polled = await Attempt(s => s.ProviderLoginStatusAsync(started.LoginId, Token())).ConfigureAwait(false);
            lock (gate)
            {
                if (mine != attempt) return;
                if (polled is null)
                {
                    Fail(Operation.SignIn, Error);
                    return;
                }
                switch (polled.State)
                {
                    case "pending":
                        continue;
                    case "done":
                        loginId = null;
                        break;
                    case "cancelled":
                        loginId = null;
                        Activity = Phase.Idle;
                        return;
                    default:
                        Fail(Operation.SignIn, polled.Error);
                        return;
                }
            }
            if (polled.ProviderStatus is { } status) Observe(status);
            // the record carries how the CLI is signed in (the live status names only the account)
            await ReadRecordAsync().ConfigureAwait(false);
            lock (gate)
            {
                if (mine == attempt) Activity = Phase.Idle;
            }
            RefreshModels();
            return;
        }
    }

    private async Task SignOutAsync(int mine)
    {
        lock (gate)
        {
            if (mine != attempt) return;
            Activity = Phase.SigningIn;
            Models = null;
        }
        var done = await Attempt(s => s.ProviderLogoutAsync(Token())).ConfigureAwait(false);
        lock (gate)
        {
            if (mine != attempt) return;
            if (done is null)
            {
                Fail(Operation.SignIn, Error);
                return;
            }
            SignedIn = false;
            AccountName = "";
            Method = "none";
            Limit = "ok";
            Activity = Phase.Idle;
        }
    }

    // The server stops whatever of the copy runs, signs it out and removes its files; the record it answers with
    // says what is left (none, or the player's own install), which the row then shows.
    private async Task UninstallAsync(int mine)
    {
        lock (gate)
        {
            if (mine != attempt) return;
            Activity = Phase.Uninstalling;
            Models = null;
        }
        var done = await Attempt(s => s.ProviderUninstallAsync(Token())).ConfigureAwait(false);
        if (done is not null) Observe(new Dictionary<string, ProviderAccountWire>(StringComparer.Ordinal) { [WireName] = done.Account });
        lock (gate)
        {
            if (mine != attempt) return;
            if (done is null)
            {
                Fail(Operation.Uninstall, Error);
                return;
            }
            Activity = Phase.Idle;
        }
    }

    private async Task ReadRecordAsync()
    {
        var record = await Attempt(s => s.ProviderAccountAsync(WireName, Token())).ConfigureAwait(false);
        if (record is not null) Observe(new Dictionary<string, ProviderAccountWire>(StringComparer.Ordinal) { [WireName] = record });
    }

    // Called under the lock.
    private void Fail(Operation operation, string error)
    {
        Activity = Phase.Failed;
        FailedOperation = operation;
        Error = error;
        loginId = null;
    }

    private static CancellationToken Token() => new CancellationTokenSource(RequestTimeout).Token;

    // One request on the live server; a missing server or a failed request becomes Error and null.
    private async Task<T?> Attempt<T>(Func<IProviderServer, Task<T>> request) where T : class
    {
        var live = server();
        if (live is null || !live.IsConnected)
        {
            lock (gate) Error = "RWAI_ProviderServerNotRunning".Translate();
            return null;
        }
        try
        {
            return await request(live).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonRpcException or IOException or InvalidOperationException or OperationCanceledException)
        {
            LogTool.Warning($"Claude Code account request failed: {ex.Message}");
            lock (gate) Error = ex.Message;
            return null;
        }
    }

    // The server's probe of the machine, as every hello reports it whatever provider the server runs.
    public void Observe(IReadOnlyDictionary<string, ProviderAccountWire> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (!accounts.TryGetValue(WireName, out var stored)) return;
        lock (gate)
        {
            Installed = stored.Installed;
            Version = stored.Version;
            Sandboxed = stored.Sandboxed;
            Managed = stored.Managed;
            // only a Claude plan counts as signed in, whatever the record says
            SignedIn = stored.SignedIn && string.Equals(stored.Method, SubscriptionMethod, StringComparison.Ordinal);
            Method = stored.Method;
            AccountName = stored.Account;
            Detail = stored.Detail;
            Limit = "ok";
        }
    }

    // The live status, as the Claude Code server's hello and heartbeat report it; another provider's says nothing
    // here. Ready means installed and signed in; a sign-in asked for means installed; neither means not found.
    public void Observe(ProviderStatusWire status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!string.Equals(status.Name, WireName, StringComparison.Ordinal)) return;
        lock (gate)
        {
            Installed = status.Ready || status.NeedsLogin;
            SignedIn = status.Ready;
            if (status.Ready) AccountName = status.Account;
            Limit = status.Limit;
            Detail = status.LimitDetail.Length > 0 ? status.LimitDetail : status.LastError;
        }
    }
}
