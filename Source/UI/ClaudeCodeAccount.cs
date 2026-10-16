namespace AICore;

// What the settings UI knows about Claude Code on this machine, the player's own install signed in through
// Anthropic's flow: every hello reports the server's probe of it (whether it is installed and at what version, how
// it is signed in, whether the Steam sandbox hides it) and the Claude Code server's heartbeat reports the live
// status (ready, a usage limit, the last error), and the last of those stays known across provider switches and
// while the server is stopped. There is no sign-in to drive from here: the player runs claude in a terminal and
// signs in there, and the strip's button opens the install page. The strip and the card read the fields each
// frame under the lock.
public sealed class ClaudeCodeAccount(Func<JsonRpcTransport?> transport)
{
    public const string WireName = "claude_cli";

    // The sign-in method the CLI reports for a Claude subscription; the others (api_key and the rest) bill elsewhere.
    public const string SubscriptionMethod = "claude.ai";

    // Where the player installs Claude Code, and where a subscriber sees the plan's usage.
    public const string InstallPage = "https://code.claude.com/docs/en/setup";
    public const string UsagePage = "https://claude.ai/settings/usage";

    private readonly Func<JsonRpcTransport?> transport = transport;
    private readonly Lock gate = new();

    public enum State
    {
        NotInstalled,
        // the launcher exists in the player's home but the server, inside the Steam snap, cannot run it
        OutsideSandbox,
        NotSignedIn,
        SignedIn,
        Limited,
    }

    public bool Installed { get; private set; }

    public string Version { get; private set; } = "";

    public bool Sandboxed { get; private set; }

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

    // The Claude Code server's live status, or null while the server up is not that one.
    public ProviderStatusWire? Live => transport() is { IsConnected: true, Provider: { Name: WireName } status } ? status : null;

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
            SignedIn = stored.SignedIn;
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
