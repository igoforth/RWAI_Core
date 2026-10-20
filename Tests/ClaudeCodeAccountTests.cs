namespace AICore.Tests;

// What the strip knows about Claude Code on this machine: the server's probe as every hello reports it, and the
// Claude Code server's live status, with no server behind the transport func.
public class ClaudeCodeAccountTests
{
    private static ProviderAccountWire Record(bool installed, bool signedIn, string method = "claude.ai", bool sandboxed = false, string detail = "") =>
        new("claude_cli", signedIn, signedIn && method == "claude.ai" ? "player@example.com" : signedIn ? method : "", "", "", installed, installed ? "2.1.301" : "", installed ? method : "", sandboxed, detail);

    private static Dictionary<string, ProviderAccountWire> Accounts(ProviderAccountWire claude) => new(StringComparer.Ordinal)
    {
        ["chatgpt"] = new("chatgpt", false, "", "", ""),
        ["claude_cli"] = claude,
    };

    private static ProviderStatusWire Status(bool ready, bool needsLogin, string limit = "ok", string limitDetail = "", string lastError = "") =>
        new("claude_cli", ready, ready ? "player@example.com" : "", "", 0, 0, 0, limit, limitDetail, lastError, needsLogin);

    [Fact]
    public void The_probe_reported_by_any_server_is_what_the_account_knows()
    {
        var account = new ClaudeCodeAccount(() => null);
        Assert.Equal(ClaudeCodeAccount.State.NotInstalled, account.Current);

        account.Observe(Accounts(Record(installed: true, signedIn: true)));

        Assert.Equal(ClaudeCodeAccount.State.SignedIn, account.Current);
        Assert.True(account.OnSubscription);
        Assert.Equal(("player@example.com", "2.1.301", "claude.ai"), (account.AccountName, account.Version, account.Method));
        Assert.Null(account.Live);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_login_that_is_not_a_claude_plan_is_not_signed_in_and_asks_for_the_plan(bool recordSaysSignedIn)
    {
        // the server reports signed_in false for it; a record that said otherwise still does not count
        var account = new ClaudeCodeAccount(() => null);
        account.Observe(Accounts(Record(installed: true, signedIn: recordSaysSignedIn, method: "api_key")));

        Assert.Equal(ClaudeCodeAccount.State.NotSignedIn, account.Current);
        Assert.False(account.OnSubscription);
        Assert.True(account.SignedInOffPlan);
        Assert.Equal(ClaudeCodeAccount.SetupStep.SignIn, ClaudeCodeAccount.NextStep(account.Current));

        account.Observe(Status(ready: false, needsLogin: true, lastError: "signed in with an API key"));
        Assert.True(account.SignedInOffPlan);

        account.Observe(Accounts(Record(installed: true, signedIn: false, method: "none")));
        Assert.False(account.SignedInOffPlan);
        account.Observe(Accounts(Record(installed: true, signedIn: true)));
        Assert.False(account.SignedInOffPlan);
        Assert.Equal(ClaudeCodeAccount.State.SignedIn, account.Current);
    }

    [Fact]
    public void Not_installed_signed_out_and_the_sandbox_are_told_apart()
    {
        var account = new ClaudeCodeAccount(() => null);

        account.Observe(Accounts(Record(installed: false, signedIn: false, detail: "no claude on PATH")));
        Assert.Equal(ClaudeCodeAccount.State.NotInstalled, account.Current);
        Assert.Equal("no claude on PATH", account.Detail);

        account.Observe(Accounts(Record(installed: false, signedIn: false, sandboxed: true, detail: "the Steam sandbox cannot run it")));
        Assert.Equal(ClaudeCodeAccount.State.OutsideSandbox, account.Current);

        account.Observe(Accounts(Record(installed: true, signedIn: false, method: "none")));
        Assert.Equal(ClaudeCodeAccount.State.NotSignedIn, account.Current);
        Assert.Equal("2.1.301", account.Version);
    }

    [Fact]
    public void The_claude_servers_live_status_replaces_the_record_and_another_providers_does_not()
    {
        var account = new ClaudeCodeAccount(() => null);
        account.Observe(Accounts(Record(installed: true, signedIn: true)));

        account.Observe(new ProviderStatusWire("chatgpt", true, "someone@example.com", "gpt-a", 0, 0, 0, "plan_cap", "", "", false));
        Assert.Equal(ClaudeCodeAccount.State.SignedIn, account.Current);

        account.Observe(Status(ready: true, needsLogin: false, limit: "plan_cap", limitDetail: "You've hit your usage limit"));
        Assert.Equal(ClaudeCodeAccount.State.Limited, account.Current);
        Assert.True(account.Limited);
        Assert.Equal("You've hit your usage limit", account.Detail);

        account.Observe(Status(ready: true, needsLogin: false));
        Assert.Equal(ClaudeCodeAccount.State.SignedIn, account.Current);
        Assert.Equal("claude.ai", account.Method);

        account.Observe(Status(ready: false, needsLogin: true, lastError: "Not logged in"));
        Assert.Equal(ClaudeCodeAccount.State.NotSignedIn, account.Current);

        account.Observe(Status(ready: false, needsLogin: false, limit: "unavailable", limitDetail: "no claude on PATH"));
        Assert.Equal(ClaudeCodeAccount.State.NotInstalled, account.Current);
    }

    [Fact]
    public void The_offered_providers_include_claude_code_between_chatgpt_and_the_players_server()
    {
        Assert.Equal([ModelProvider.Local, ModelProvider.ChatGpt, ModelProvider.ClaudeCode, ModelProvider.CustomServer], ModelProviders.Offered);
        Assert.Equal("Claude Code", ProviderNotice.ProviderName(ModelProvider.ClaudeCode));
        Assert.Equal("claude_cli", ClaudeCodeAccount.WireName);
    }

    [Theory]
    [InlineData(ClaudeCodeAccount.State.NotInstalled, ClaudeCodeAccount.SetupStep.Install)]
    [InlineData(ClaudeCodeAccount.State.OutsideSandbox, ClaudeCodeAccount.SetupStep.Install)]
    [InlineData(ClaudeCodeAccount.State.NotSignedIn, ClaudeCodeAccount.SetupStep.SignIn)]
    [InlineData(ClaudeCodeAccount.State.SignedIn, ClaudeCodeAccount.SetupStep.None)]
    [InlineData(ClaudeCodeAccount.State.Limited, ClaudeCodeAccount.SetupStep.None)]
    public void Setting_up_installs_when_no_copy_runs_and_signs_in_when_not_signed_in(ClaudeCodeAccount.State state, ClaudeCodeAccount.SetupStep step) =>
        Assert.Equal(step, ClaudeCodeAccount.NextStep(state));

    private static (ClaudeCodeAccount Account, FakeClaudeServer Server, List<string> Opened) Setup(ProviderAccountWire record)
    {
        var server = new FakeClaudeServer();
        var opened = new List<string>();
        var account = new ClaudeCodeAccount(() => server, opened.Add) { PollInterval = TimeSpan.FromMilliseconds(10) };
        server.Account = account;
        account.Observe(Accounts(record));
        return (account, server, opened);
    }

    private static void Settle(ClaudeCodeAccount account) =>
        Assert.True(SpinWait.SpinUntil(() => !account.Busy && !account.Pending, 5000), $"still {account.Activity}");

    [Fact]
    public void Setup_installs_the_release_then_opens_claude_codes_own_sign_in_in_the_browser()
    {
        var (account, server, opened) = Setup(Record(installed: false, signedIn: false, sandboxed: true, detail: "the Steam sandbox cannot run it"));
        server.InstallPolls.Enqueue(new("downloading", 42, 42, 100, "2.1.292", ""));
        server.InstallPolls.Enqueue(new("done", 100, 100, 100, "2.1.292", ""));
        server.Records.Enqueue(new("claude_cli", false, "", "", "", true, "2.1.292", "none", false, "the copy RimWorldAI installed", Managed: true));
        server.LoginPolls.Enqueue(new("pending", "", null));
        server.LoginPolls.Enqueue(new("done", "", Status(ready: true, needsLogin: false)));
        server.Records.Enqueue(new("claude_cli", true, "player@example.com", "", "", true, "2.1.292", "claude.ai", false, "the copy RimWorldAI installed", Managed: true));

        account.RequestSetup();
        Assert.Equal(ClaudeCodeAccount.Phase.Starting, account.Activity);
        account.Pump(RuntimeState.Starting);
        Settle(account);

        Assert.Equal(["install:False", "install_status", "install_status", "account", "login", "login_status:login-1", "login_status:login-1", "account"], server.Calls.Take(8));
        Assert.True(SpinWait.SpinUntil(() => server.Calls.Contains("models", StringComparer.Ordinal), 5000), "the alias list is fetched once signed in");
        Assert.Contains((ClaudeCodeAccount.Phase.Installing, 42), server.SeenWhilePolling);
        Assert.Equal([FakeClaudeServer.Page], opened);
        Assert.Equal(ClaudeCodeAccount.Phase.Idle, account.Activity);
        Assert.Equal(ClaudeCodeAccount.State.SignedIn, account.Current);
        Assert.True(account.OnSubscription);
        Assert.True(account.Managed);
        Assert.Equal(("player@example.com", "2.1.292"), (account.AccountName, account.Version));
    }

    [Fact]
    public void An_installed_copy_goes_straight_to_the_sign_in_and_a_refused_one_says_what_claude_code_said()
    {
        var (account, server, opened) = Setup(Record(installed: true, signedIn: false, method: "none"));
        server.LoginPolls.Enqueue(new("failed", "claude auth login exited 1: OAuth error: access denied", null));

        account.RequestSetup();
        account.Pump(RuntimeState.Starting);
        Settle(account);

        Assert.DoesNotContain(server.Calls, call => call.StartsWith("install", StringComparison.Ordinal));
        Assert.Single(opened);
        Assert.Equal(ClaudeCodeAccount.Phase.Failed, account.Activity);
        Assert.Equal(ClaudeCodeAccount.Operation.SignIn, account.FailedOperation);
        Assert.Contains("access denied", account.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_download_that_does_not_verify_stops_the_setup_before_any_sign_in()
    {
        var (account, server, opened) = Setup(Record(installed: false, signedIn: false));
        server.InstallPolls.Enqueue(new("failed", 100, 100, 100, "2.1.292", "Claude Code 2.1.292 did not verify (checksum mismatch); the download was discarded"));

        account.RequestSetup();
        account.Pump(RuntimeState.Starting);
        Settle(account);

        Assert.Equal(ClaudeCodeAccount.Phase.Failed, account.Activity);
        Assert.Equal(ClaudeCodeAccount.Operation.Install, account.FailedOperation);
        Assert.Contains("did not verify", account.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("login", server.Calls);
        Assert.Empty(opened);
        Assert.Equal(ClaudeCodeAccount.State.NotInstalled, account.Current);
    }

    [Fact]
    public void Cancelling_a_sign_in_in_the_browser_cancels_it_on_the_server()
    {
        var (account, server, _) = Setup(Record(installed: true, signedIn: false, method: "none"));
        server.KeepPending = true;

        account.RequestSetup();
        account.Pump(RuntimeState.Online);
        Assert.True(SpinWait.SpinUntil(() => server.Calls.Contains("login", StringComparer.Ordinal), 5000));
        Assert.True(SpinWait.SpinUntil(() => server.Calls.Contains("login_status:login-1", StringComparer.Ordinal), 5000));
        account.Cancel();

        Assert.Equal(ClaudeCodeAccount.Phase.Idle, account.Activity);
        Assert.True(SpinWait.SpinUntil(() => server.Calls.Contains("login_cancel:login-1", StringComparer.Ordinal), 5000));
        Assert.Equal(ClaudeCodeAccount.State.NotSignedIn, account.Current);
    }

    [Fact]
    public void A_request_waits_for_the_claude_code_server_and_a_sign_out_forgets_the_account()
    {
        var (account, server, _) = Setup(Record(installed: true, signedIn: true));
        var up = server.Provider;
        server.Provider = new ProviderStatusWire("chatgpt", true, "someone@example.com", "", 0, 0, 0, "ok", "", "", false);

        account.RequestSignOut();
        account.Pump(RuntimeState.Starting);
        Assert.True(account.Pending);
        Assert.Empty(server.Calls);

        server.Provider = up;
        account.Pump(RuntimeState.Online);
        Settle(account);

        Assert.Equal(["logout"], server.Calls);
        Assert.False(account.SignedIn);
        Assert.Equal(ClaudeCodeAccount.State.NotSignedIn, account.Current);
    }

    private static ProviderAccountWire Managed() =>
        new("claude_cli", true, "player@example.com", "", "", true, "2.1.292", "claude.ai", false, "the copy RimWorldAI installed, Claude Code 2.1.292", Managed: true);

    [Fact]
    public void Uninstalling_runs_on_whatever_server_is_up_and_leaves_the_row_not_installed()
    {
        var (account, server, _) = Setup(Managed());
        // ChatGPT answers: the uninstall goes to that server, the provider stays as it is
        server.Provider = new ProviderStatusWire("chatgpt", true, "someone@example.com", "", 0, 0, 0, "ok", "", "", false);
        Assert.True(account.Managed);

        account.RequestUninstall();
        Assert.Equal(ClaudeCodeAccount.Phase.Starting, account.Activity);
        account.Pump(RuntimeState.Online);
        Settle(account);

        Assert.Equal(["uninstall"], server.Calls);
        Assert.Contains(ClaudeCodeAccount.Phase.Uninstalling, server.SeenWhileUninstalling);
        Assert.Equal(ClaudeCodeAccount.Phase.Idle, account.Activity);
        Assert.Equal(ClaudeCodeAccount.State.NotInstalled, account.Current);
        Assert.False(account.Managed);
        Assert.False(account.SignedIn);
        Assert.Equal(ClaudeCodeAccount.SetupStep.Install, ClaudeCodeAccount.NextStep(account.Current));
        Assert.Null(account.Models);
    }

    [Fact]
    public void An_uninstall_that_did_not_finish_keeps_the_copy_known_and_says_why()
    {
        var (account, server, _) = Setup(Managed());
        server.UninstallFailure = new JsonRpcException(-32603, "could not remove claude.exe: in use");

        account.RequestUninstall();
        account.Pump(RuntimeState.Online);
        Assert.True(SpinWait.SpinUntil(() => account.Activity == ClaudeCodeAccount.Phase.Failed, 5000), $"still {account.Activity}");

        Assert.Equal(ClaudeCodeAccount.Operation.Uninstall, account.FailedOperation);
        Assert.Contains("in use", account.Error, StringComparison.Ordinal);
        Assert.Equal(ClaudeCodeAccount.State.SignedIn, account.Current);
        Assert.True(account.Managed);
    }
}

// The Claude Code server as the account sees it, answering from queues and recording each call.
internal sealed class FakeClaudeServer : IProviderServer
{
    public const string Page = "https://claude.com/cai/oauth/authorize?redirect_uri=http%3A%2F%2Flocalhost%3A43645%2Fcallback";

    private readonly Lock gate = new();
    private readonly List<string> calls = [];

    public ClaudeCodeAccount? Account { get; set; }

    public Queue<ProviderInstallStatusResult> InstallPolls { get; } = new();

    public Queue<ProviderLoginStatusResult> LoginPolls { get; } = new();

    public Queue<ProviderAccountWire> Records { get; } = new();

    public bool KeepPending { get; set; }

    public Exception? UninstallFailure { get; set; }

    public List<ClaudeCodeAccount.Phase> SeenWhileUninstalling { get; } = [];

    public List<(ClaudeCodeAccount.Phase Phase, int Percent)> SeenWhilePolling { get; } = [];

    public List<string> Calls
    {
        get
        {
            lock (gate) return [.. calls];
        }
    }

    public bool IsConnected => true;

    public ProviderStatusWire? Provider { get; set; } = new("claude_cli", false, "", "", 0, 0, 0, "ok", "", "", true);

    private T Record<T>(string call, T result)
    {
        lock (gate) calls.Add(call);
        return result;
    }

    public Task<ProviderAccountWire> ProviderAccountAsync(string provider, CancellationToken token) =>
        Task.FromResult(Record("account", Records.Count > 0 ? Records.Dequeue() : new ProviderAccountWire(provider, false, "", "", "")));

    public Task<ProviderLoginResult> ProviderLoginAsync(CancellationToken token) => Task.FromResult(Record("login", new ProviderLoginResult("login-1", Page)));

    public Task<ProviderLoginStatusResult> ProviderLoginStatusAsync(string loginId, CancellationToken token) =>
        Task.FromResult(Record($"login_status:{loginId}", KeepPending || LoginPolls.Count == 0 ? new ProviderLoginStatusResult("pending", "", null) : LoginPolls.Dequeue()));

    public Task<EmptyResult> ProviderLoginCancelAsync(string loginId, CancellationToken token) => Task.FromResult(Record($"login_cancel:{loginId}", new EmptyResult()));

    public Task<ProviderLogoutResult> ProviderLogoutAsync(CancellationToken token) => Task.FromResult(Record("logout", new ProviderLogoutResult(true)));

    public Task<ProviderModelsResult> ProviderModelsAsync(CancellationToken token) =>
        Task.FromResult(Record("models", new ProviderModelsResult([new ProviderModelWire("fable", "Fable")])));

    public Task<ProviderInstallStatusResult> ProviderInstallAsync(bool update, CancellationToken token) =>
        Task.FromResult(Record($"install:{update}", new ProviderInstallStatusResult("resolving", 0, 0, 0, "", "")));

    public Task<ProviderUninstallResult> ProviderUninstallAsync(CancellationToken token)
    {
        if (Account is { } account) SeenWhileUninstalling.Add(account.Activity);
        _ = Record("uninstall", 0);
        return UninstallFailure is { } failure
            ? Task.FromException<ProviderUninstallResult>(failure)
            : Task.FromResult(new ProviderUninstallResult(true, new ProviderAccountWire("claude_cli", false, "", "", "", false, "", "", false, "no claude")));
    }

    public Task<ProviderInstallStatusResult> ProviderInstallStatusAsync(CancellationToken token)
    {
        if (Account is { } account) SeenWhilePolling.Add((account.Activity, account.InstallPercent));
        return Task.FromResult(Record("install_status", InstallPolls.Dequeue()));
    }
}
