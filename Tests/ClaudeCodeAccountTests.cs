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

    [Fact]
    public void An_api_key_login_is_signed_in_but_not_on_the_subscription()
    {
        var account = new ClaudeCodeAccount(() => null);
        account.Observe(Accounts(Record(installed: true, signedIn: true, method: "api_key")));

        Assert.Equal(ClaudeCodeAccount.State.SignedIn, account.Current);
        Assert.False(account.OnSubscription);
        Assert.Equal("api_key", account.AccountName);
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
}
