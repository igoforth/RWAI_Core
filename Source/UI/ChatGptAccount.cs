using UnityEngine;
using Verse;

namespace AICore;

// The ChatGPT account as the settings UI drives it: the sign-in (start it on the server, open the page the
// server names in the browser, poll until the browser came back, keep the account's model list), the sign-out,
// and what is known about the account whatever server runs: every hello reports the record on disk and the
// ChatGPT server's heartbeat reports the live status, and the last of those stays known across provider
// switches and while the server is stopped. Everything runs on the thread pool against the live transport; the
// strip and the card read the fields each frame under the lock.
public sealed class ChatGptAccount(Func<JsonRpcTransport?> transport)
{
    public const string WireName = "chatgpt";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private readonly Lock gate = new();
    private string? loginId;
    // Each sign-in attempt gets a number; a poll loop stops once a newer attempt or a cancel moved it on.
    private int attempt;
    private Request pending;

    private enum Request
    {
        None,
        SignIn,
        SignOut,
    }

    public enum Phase
    {
        Idle,
        Starting,
        WaitingForBrowser,
        // the server started the returning authorization after a registration; the browser was opened again
        Finishing,
        Failed,
    }

    public Phase Current { get; private set; }

    // A sign-in or sign-out asked for before the ChatGPT server was up: the strip and the card pump it until the
    // server answers.
    public bool Pending => pending != Request.None;

    private DateTime pendingSince;

    // What is known about the account: the label (the email) and whether it is signed in with plan use granted,
    // from the last record or live status reported; Limit is the live status's while the ChatGPT server runs
    // and "ok" otherwise.
    public string AccountName { get; private set; } = "";

    public bool SignedIn { get; private set; }

    public string Limit { get; private set; } = "ok";

    public bool Limited => !string.Equals(Limit, "ok", StringComparison.Ordinal);

    // The record on disk, as every hello reports it whatever provider the server runs.
    public void Observe(IReadOnlyDictionary<string, ProviderAccountWire> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (!accounts.TryGetValue(WireName, out var stored)) return;
        lock (gate)
        {
            SignedIn = stored.SignedIn;
            AccountName = stored.Account;
            Limit = "ok";
        }
    }

    // The live status, as the ChatGPT server's hello and heartbeat report it; another provider's status says nothing here.
    public void Observe(ProviderStatusWire status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!string.Equals(status.Name, WireName, StringComparison.Ordinal)) return;
        lock (gate)
        {
            SignedIn = status is { NeedsLogin: false, Account.Length: > 0 };
            AccountName = status.Account;
            Limit = status.Limit;
        }
    }

    // What went wrong with the last sign-in, sign-out or model request, for the card.
    public string Error { get; private set; } = "";

    // The server's machine-readable reason for the last failed sign-in; "plan_required" when the account's ChatGPT
    // plan does not allow other apps (a Free account), which is for the player to change on the plan page.
    public string ErrorCode { get; private set; } = "";

    public const string PlansPage = "https://chatgpt.com/#pricing";

    // Where the player sees what this mod used, caps it or disconnects it.
    public const string UsagePage = "https://chatgpt.com/settings/usage";

    public bool PlanNeeded => Current == Phase.Failed && string.Equals(ErrorCode, "plan_required", StringComparison.Ordinal);

    // The notice for the last failure: the plan page's reason when the plan is the cause, the generic one otherwise.
    public static void ShowError(ChatGptAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.PlanNeeded)
            ErrorNotice.Show("RWAI_PlanNeededTitle".Translate(), "RWAI_PlanNeededReason".Translate(), account.Error);
        else
            ErrorNotice.Show("RWAI_SignInFailedTitle".Translate(), "RWAI_SignInFailedReason".Translate(), account.Error);
    }

    public IReadOnlyList<ProviderModelWire>? Models { get; private set; }

    // The ChatGPT server's live status (usage, limit, model), or null while the server up is not that one.
    public ProviderStatusWire? Live => transport() is { IsConnected: true, Provider: { Name: WireName } status } ? status : null;

    // Ask for a sign-in whatever the server's state; Pump starts it once the ChatGPT server is connected.
    public void RequestSignIn() => Ask(Request.SignIn);

    // Ask for a sign-out the same way: the record is the server's to delete, so the ChatGPT server has to be up.
    public void RequestSignOut() => Ask(Request.SignOut);

    private void Ask(Request request)
    {
        lock (gate)
        {
            if (Current is Phase.Starting or Phase.WaitingForBrowser or Phase.Finishing) return;
            pending = request;
            pendingSince = DateTime.UtcNow;
            Error = "";
        }
    }

    // Called each frame by whoever draws the account: a pending request begins when the ChatGPT server is up, and
    // is dropped when the runtime has come to rest without one (after a short grace for the start to be queued).
    public void Pump(RuntimeState state)
    {
        Request begin;
        lock (gate)
        {
            if (pending == Request.None) return;
            begin = Live is not null ? pending : Request.None;
            if (begin == Request.None && state is RuntimeState.Disabled or RuntimeState.Faulted && DateTime.UtcNow - pendingSince > TimeSpan.FromSeconds(3))
            {
                pending = Request.None;
                Current = Phase.Failed;
                Error = "RWAI_ProviderServerNotRunning".Translate();
                return;
            }
            if (begin != Request.None) pending = Request.None;
        }
        if (begin == Request.SignIn) BeginSignIn();
        else if (begin == Request.SignOut) SignOut();
    }

    public void BeginSignIn()
    {
        lock (gate)
        {
            if (Current is Phase.Starting or Phase.WaitingForBrowser or Phase.Finishing) return;
            Current = Phase.Starting;
            Error = "";
            var mine = ++attempt;
            _ = Task.Run(() => SignInAsync(mine), CancellationToken.None);
        }
    }

    public void CancelSignIn()
    {
        string? id;
        lock (gate)
        {
            pending = Request.None;
            if (Current is not (Phase.Starting or Phase.WaitingForBrowser or Phase.Finishing)) return;
            id = loginId;
            attempt++;
            Finish(Phase.Idle, "");
        }
        if (id is not null)
            _ = Task.Run(async () => await Attempt(t => t.ProviderLoginCancelAsync(id, Token())).ConfigureAwait(false), CancellationToken.None);
    }

    // Sign out on the ChatGPT server that is up; the account is forgotten here as soon as the server confirms.
    public void SignOut()
    {
        lock (gate) Models = null;
        _ = Task.Run(async () =>
        {
            if (await Attempt(t => t.ProviderLogoutAsync(Token())).ConfigureAwait(false) is null) return;
            lock (gate)
            {
                SignedIn = false;
                AccountName = "";
                Limit = "ok";
            }
        }, CancellationToken.None);
    }

    public void RefreshModels()
    {
        _ = Task.Run(async () =>
        {
            var models = await Attempt(t => t.ProviderModelsAsync(Token())).ConfigureAwait(false);
            if (models is null) return;
            lock (gate) Models = models.Models;
        }, CancellationToken.None);
    }

    // The settings page is being left; a sign-in that is still waiting keeps polling, nothing else to drop.
    public void Forget()
    {
        lock (gate) Models = null;
    }

    private async Task SignInAsync(int mine)
    {
        var started = await Attempt(t => t.ProviderLoginAsync(Token())).ConfigureAwait(false);
        lock (gate)
        {
            if (mine != attempt) return;
            if (started is null)
            {
                Finish(Phase.Failed, Error);
                return;
            }
            loginId = started.LoginId;
            Current = Phase.WaitingForBrowser;
        }
        await GameThread.Perform(() => Application.OpenURL(started.BrowserLink)).ConfigureAwait(false);
        var openedLeg = 1;
        while (true)
        {
            await Task.Delay(PollInterval, CancellationToken.None).ConfigureAwait(false);
            lock (gate)
            {
                if (mine != attempt) return;
            }
            var polled = await Attempt(t => t.ProviderLoginStatusAsync(started.LoginId, Token())).ConfigureAwait(false);
            lock (gate)
            {
                if (mine != attempt) return;
                if (polled is null)
                {
                    Finish(Phase.Failed, Error);
                    return;
                }
                if (string.Equals(polled.State, "pending", StringComparison.Ordinal) && polled.Leg > openedLeg && !string.IsNullOrEmpty(polled.BrowserLink))
                {
                    openedLeg = polled.Leg;
                    Current = Phase.Finishing;
                    var link = polled.BrowserLink;
                    _ = Task.Run(() => GameThread.Perform(() => Application.OpenURL(link)), CancellationToken.None);
                    continue;
                }
                switch (polled.State)
                {
                    case "pending":
                        continue;
                    case "done":
                        Finish(Phase.Idle, "");
                        break;
                    case "cancelled":
                        Finish(Phase.Idle, "");
                        return;
                    default:
                        Finish(Phase.Failed, polled.Error);
                        ErrorCode = polled.ErrorCode;
                        return;
                }
            }
            RefreshModels();
            return;
        }
    }

    private void Finish(Phase phase, string error)
    {
        Current = phase;
        Error = error;
        ErrorCode = "";
        loginId = null;
    }

    private static CancellationToken Token() => new CancellationTokenSource(RequestTimeout).Token;

    // One request on the live transport; a missing server or a failed request becomes Error and null.
    private async Task<T?> Attempt<T>(Func<JsonRpcTransport, Task<T>> request) where T : class
    {
        var live = transport();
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
            LogTool.Warning($"ChatGPT account request failed: {ex.Message}");
            lock (gate) Error = ex.Message;
            return null;
        }
    }
}
