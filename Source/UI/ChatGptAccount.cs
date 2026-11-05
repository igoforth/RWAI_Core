using AICore.Providers;
using UnityEngine;
using Verse;

namespace AICore;

// The ChatGPT account as the settings UI drives it: the sign-in (start it on the provider, open the page it names in
// the browser, poll until the browser came back, keep the account's model list), the sign-out, and what is known
// about the account whatever provider answers: the record on disk as it was last read, and the live status while
// ChatGPT is the provider running, kept across provider switches. Everything runs on the thread pool against the
// provider; the strip and the card read the fields each frame under the lock.
public sealed class ChatGptAccount(Func<IChatGptAccount?> provider, Func<bool>? active = null, Action<string>? openUrl = null)
{
    public const string WireName = "chatgpt";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private readonly Lock gate = new();
    private readonly Action<string> open = openUrl ?? (link => GameThread.Perform(() => Application.OpenURL(link)));
    private readonly Func<bool>? running = active;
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
        // the provider started the returning authorization after a registration; the browser was opened again
        Finishing,
        Failed,
    }

    public Phase Current { get; private set; }

    // A sign-in or sign-out asked for before ChatGPT was the provider running: the strip and the card pump it until
    // it is.
    public bool Pending => pending != Request.None;

    private DateTime pendingSince;

    // What is known about the account: the label (the email) and whether it is signed in with plan use granted, from
    // the last record or live status reported; Limit is the live status's while ChatGPT runs and "ok" otherwise.
    public string AccountName { get; private set; } = "";

    public bool SignedIn { get; private set; }

    public string Limit { get; private set; } = "ok";

    public bool Limited => !string.Equals(Limit, "ok", StringComparison.Ordinal);

    // The record on disk, as the provider reads it without the network.
    public void Observe(ProviderAccountWire stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (!string.Equals(stored.Name, WireName, StringComparison.Ordinal)) return;
        lock (gate)
        {
            SignedIn = stored.SignedIn;
            AccountName = stored.Account;
            Limit = "ok";
        }
    }

    // The records every hosted provider reports by wire name; ChatGPT's is what the account knows.
    public void Observe(IReadOnlyDictionary<string, ProviderAccountWire> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        if (accounts.TryGetValue(WireName, out var stored)) Observe(stored);
    }

    // The live status, as the ChatGPT provider reports it; another provider's status says nothing here.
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

    // The provider's machine-readable reason for the last failed sign-in; "plan_required" when the account's ChatGPT
    // plan does not allow other apps (a Free account), which is for the player to change on the plan page.
    public string ErrorCode { get; private set; } = "";

    public const string PlansPage = "https://chatgpt.com/#pricing";

    // Where the player sees what this mod used, caps it or disconnects it.
    public const string UsagePage = "https://chatgpt.com/settings/usage";

    public bool PlanNeeded => Current == Phase.Failed && string.Equals(ErrorCode, ProviderErrorCodes.PlanRequired, StringComparison.Ordinal);

    // The notice for the last failure: the plan page's reason when the plan is the cause, the generic one otherwise.
    public static void ShowError(ChatGptAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.PlanNeeded)
            ErrorNotice.Show("RWAI_PlanNeededTitle".Translate(), "RWAI_PlanNeededReason".Translate(), account.Error);
        else
            ErrorNotice.Show("RWAI_SignInFailedTitle".Translate(), "RWAI_SignInFailedReason".Translate(), account.Error);
    }

    // The ChatGPT provider's live status (usage, limit, model) while it is the provider running, else null.
    public ProviderStatusWire? Live => running?.Invoke() == true ? provider()?.Status.ToWire() : null;

    // Ask for a sign-in whatever the runtime's state; Pump starts it once ChatGPT is the provider running.
    public void RequestSignIn() => Ask(Request.SignIn);

    // Ask for a sign-out the same way.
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

    // Called each frame by whoever draws the account: a pending request begins when ChatGPT is the provider running,
    // and is dropped when the runtime has come to rest without one (after a short grace for the start to be queued).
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
            _ = Task.Run(async () => await Attempt(async p =>
            {
                await p.LoginCancelAsync(id).ConfigureAwait(false);
                return id;
            }).ConfigureAwait(false), CancellationToken.None);
    }

    // Sign out on the provider; the account is forgotten here as soon as it confirms.
    public void SignOut()
    {
        _ = Task.Run(async () =>
        {
            if (await Attempt(async p => (object)await p.LogoutAsync(Token()).ConfigureAwait(false)).ConfigureAwait(false) is null) return;
            lock (gate)
            {
                SignedIn = false;
                AccountName = "";
                Limit = "ok";
            }
        }, CancellationToken.None);
    }

    private async Task SignInAsync(int mine)
    {
        var started = await Attempt(p => p.LoginStartAsync(Token())).ConfigureAwait(false);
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
        open(started.BrowserLink);
        var openedLeg = started.Leg;
        while (true)
        {
            await Task.Delay(PollInterval, CancellationToken.None).ConfigureAwait(false);
            lock (gate)
            {
                if (mine != attempt) return;
            }
            var polled = await Attempt(p => Task.FromResult(p.LoginStatus(started.LoginId))).ConfigureAwait(false);
            string? reopen = null;
            lock (gate)
            {
                if (mine != attempt) return;
                if (polled is null)
                {
                    Finish(Phase.Failed, Error);
                    return;
                }
                if (polled.State == ChatGptLoginState.Pending)
                {
                    if (polled.Leg > openedLeg && polled.BrowserLink.Length > 0)
                    {
                        openedLeg = polled.Leg;
                        Current = Phase.Finishing;
                        reopen = polled.BrowserLink;
                    }
                }
                else if (polled.State is ChatGptLoginState.Done or ChatGptLoginState.Cancelled) Finish(Phase.Idle, "");
                else
                {
                    Finish(Phase.Failed, polled.Error);
                    ErrorCode = polled.ErrorCode;
                }
            }
            if (reopen is not null) open(reopen);
            if (polled.State == ChatGptLoginState.Pending) continue;
            if (polled.State == ChatGptLoginState.Done && provider() is { } signedIn) Observe(signedIn.Status.ToWire());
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

    // One request on the provider; a missing provider or a failed request becomes Error and null.
    private async Task<T?> Attempt<T>(Func<IChatGptAccount, Task<T>> request) where T : class
    {
        var live = provider();
        if (live is null)
        {
            lock (gate) Error = "RWAI_ProviderServerNotRunning".Translate();
            return null;
        }
        try
        {
            return await request(live).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ProviderException or ChatGptAuthException or IOException or InvalidOperationException or OperationCanceledException)
        {
            LogTool.Warning($"ChatGPT account request failed: {ex.Message}");
            lock (gate) Error = ex.Message;
            return null;
        }
    }
}
