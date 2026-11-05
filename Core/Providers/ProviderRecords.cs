namespace AICore.Providers;

// A provider's account and usage as the settings UI reads it: Account is the signed-in account's label ("local" for
// the launched llamafile, the address for a server the player runs, empty while signed out), NeedsLogin says the
// player has to sign in first, Limit is ok, plan_cap or unavailable (ProviderLimits.WireName).
public sealed record ProviderStatusView(
    string Name,
    bool Ready,
    string Account,
    string Model,
    int Requests,
    long TokensIn,
    long TokensOut,
    string Limit,
    string LimitDetail,
    string LastError,
    bool NeedsLogin,
    // the model each tier of jobs runs on, on ChatGPT and Claude Code (the provider picks per task); empty otherwise
    IReadOnlyList<TierModelView>? TierModels = null);

// Tier is fast (conversations, memories, translations), balanced (art, books, legends, epitaphs, sagas, personas)
// or strong (origins); Model is what the provider is sent and Name what the player reads.
public sealed record TierModelView(string Tier, string Model, string Name);

// A hosted provider's record on disk: SignedIn says the record lets the provider answer (a ChatGPT account with
// the plan permission, a server with an address), Account is its label (the email or the address), Model the
// model the record names, ExpiresAt the access token's expiry when it has one.
// A provider that is a program on the player's machine (Claude Code) adds Installed and its Version, Method (how it
// is signed in, "claude.ai" for a subscription), Sandboxed when the program exists on the computer but the game
// cannot run it (the Steam snap), Detail in plain words (which copy answers when one runs), and Managed when the
// copy that answers is the one the mod installed for the player under RWAI/bin/claude/.
public sealed record ProviderAccount(
    string Name,
    bool SignedIn,
    string Account,
    string Model,
    string ExpiresAt,
    bool Installed = true,
    string Version = "",
    string Method = "",
    bool Sandboxed = false,
    string Detail = "",
    bool Managed = false);

// A started sign-in: its id for the status polls and the authorization page the player opens.
public sealed record ProviderLoginResult(string LoginId, string BrowserLink);

// State is pending, done, failed or cancelled. Leg is 1 for the registration or a plain reauthorization and 2 for
// the returning authorization the provider starts itself when a registration's one-time code is refused; the
// browser opens BrowserLink again when the leg changes.
public sealed record ProviderLoginStatusResult(string State, string Error, ProviderStatusView? ProviderStatus, int Leg = 1, string? BrowserLink = null, string ErrorCode = "");

public sealed record ProviderLogoutResult(bool Revoked);

// The install of a provider's program (Claude Code): State is idle, resolving, downloading, verifying, done or
// failed; Percent and the byte counts follow the download, Version is the release being installed and Error says
// why a failed install stopped.
public sealed record ProviderInstallStatusResult(string State, int Percent, long BytesDone, long TotalBytes, string Version, string Error);

// The uninstall of the Claude Code the mod installed: SignedOut says whether the copy's own logout confirmed before
// its files were removed, Account is the Claude Code record as it reads afterwards (the player's own install, or
// none).
public sealed record ProviderUninstallResult(bool SignedOut, ProviderAccount Account);

// A model a server the player runs offers: the slug the request names and the name the player reads.
public sealed record ProviderModel(string Slug, string DisplayName);

// A server the player runs: the saved address and model, and whether a key is saved (never the key itself);
// Shape and Grammar say what the endpoint was found to accept, null until probed.
public sealed record ProviderConfigResult(string Address, string Model, bool HasKey, string? Shape, bool? Grammar);
