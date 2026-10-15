using UnityEngine;
using Verse;

namespace AICore;

// The ChatGPT sign-in as the Runtime card drives it: start it on the server, open the page the server names in
// the browser, poll until the browser came back, and keep the account's model list. Everything runs on the thread
// pool against the live transport; the card reads the fields each frame under the lock.
public sealed class ChatGptAccount(Func<JsonRpcTransport?> transport)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private readonly Lock gate = new();
    private string? loginId;
    // Each sign-in attempt gets a number; a poll loop stops once a newer attempt or a cancel moved it on.
    private int attempt;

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

    // A sign-in asked for before the ChatGPT server was up: the strip and the card pump it until the server answers.
    public bool Pending { get; private set; }

    private DateTime pendingSince;

    // What went wrong with the last sign-in, sign-out or model request, for the card.
    public string Error { get; private set; } = "";

    // The server's machine-readable reason for the last failed sign-in; "plan_required" when the account's ChatGPT
    // plan does not allow other apps (a Free account), which is for the player to change on the plan page.
    public string ErrorCode { get; private set; } = "";

    public const string PlansPage = "https://chatgpt.com/#pricing";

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

    // The last status the heartbeat brought, or null while no server is up.
    public ProviderStatusWire? Status => transport()?.Provider;

    public bool SignedIn => Status is { NeedsLogin: false, Account.Length: > 0 };

    // Ask for a sign-in whatever the server's state; Pump starts it once the ChatGPT server is connected.
    public void RequestSignIn()
    {
        lock (gate)
        {
            if (Current is Phase.Starting or Phase.WaitingForBrowser or Phase.Finishing) return;
            Pending = true;
            pendingSince = DateTime.UtcNow;
            Error = "";
        }
    }

    // Called each frame by whoever draws the account: a pending sign-in begins when the ChatGPT server is up, and
    // is dropped when the runtime has come to rest without one (after a short grace for the start to be queued).
    public void Pump(RuntimeState state)
    {
        bool begin;
        lock (gate)
        {
            if (!Pending) return;
            var live = transport();
            begin = live is { IsConnected: true } && live.Provider is { Name: "chatgpt" };
            if (!begin && state is RuntimeState.Disabled or RuntimeState.Faulted && DateTime.UtcNow - pendingSince > TimeSpan.FromSeconds(3))
            {
                Pending = false;
                Current = Phase.Failed;
                Error = "RWAI_ProviderServerNotRunning".Translate();
                return;
            }
            if (begin) Pending = false;
        }
        if (begin) BeginSignIn();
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
            Pending = false;
            if (Current is not (Phase.Starting or Phase.WaitingForBrowser or Phase.Finishing)) return;
            id = loginId;
            attempt++;
            Finish(Phase.Idle, "");
        }
        if (id is not null)
            _ = Task.Run(async () => await Attempt(t => t.ProviderLoginCancelAsync(id, Token())).ConfigureAwait(false), CancellationToken.None);
    }

    public void SignOut()
    {
        lock (gate) Models = null;
        _ = Task.Run(async () => await Attempt(t => t.ProviderLogoutAsync(Token())).ConfigureAwait(false), CancellationToken.None);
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
