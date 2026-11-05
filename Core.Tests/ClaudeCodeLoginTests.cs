using AICore.Providers;

namespace AICore.Tests;

// The managed copy and the CLI's own sign-in, over a shell script that stands in for claude: it answers --version
// and auth status from its config directory, and auth login the way Claude Code 2.1.301 does with stdout not a
// terminal (prints a paste-code URL, hands the loopback URL to $BROWSER, waits). POSIX only: a shell script runs.
public class ClaudeCodeLoginTests : IDisposable
{
    private const string Loopback = "https://claude.com/cai/oauth/authorize?code=true&client_id=c&response_type=code&redirect_uri=http%3A%2F%2Flocalhost%3A43645%2Fcallback&state=s";
    private const string Paste = "https://claude.com/cai/oauth/authorize?code=true&client_id=c&redirect_uri=https%3A%2F%2Fplatform.claude.com%2Foauth%2Fcode%2Fcallback&state=s";
    private const string SignedIn = """{"loggedIn":true,"authMethod":"claude.ai","email":"player@example.com","subscriptionType":"pro"}""";
    private const string SignedOut = """{"loggedIn":false,"authMethod":"none"}""";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly string FakeClaude = $$"""
        #!/bin/sh
        cfg="${CLAUDE_CONFIG_DIR:-$HOME/.claude}"
        mkdir -p "$cfg"
        env > "$cfg/env-$1-$2"
        case "$1" in
          --version) echo "2.1.292 (Claude Code)"; exit 0;;
          auth)
            case "$2" in
              status)
                if [ -f "$cfg/signed-in" ]; then echo '{{SignedIn}}'; exit 0; fi
                echo '{{SignedOut}}'; exit 1;;
              login)
                echo "Opening browser to sign in…"
                echo "If the browser didn't open, visit: {{Paste}}"
                "$BROWSER" '{{Loopback}}'
                printf 'Paste code here if prompted > '
                while [ ! -f "$cfg/browser-came-back" ] && [ ! -f "$cfg/browser-refused" ]; do sleep 0.05; done
                if [ -f "$cfg/browser-refused" ]; then echo "OAuth error: access denied" >&2; exit 1; fi
                touch "$cfg/signed-in"; echo "Login successful."; exit 0;;
              logout) rm -f "$cfg/signed-in"; echo "Successfully logged out from your Anthropic account."; exit 0;;
            esac;;
        esac
        exit 2

        """;

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "rwai-claude-login-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHttpHandler _handler = new();
    private readonly HttpClient _http;

    public ClaudeCodeLoginTests()
    {
        _http = _handler.CreateClient();
        _ = Directory.CreateDirectory(Path.Combine(_tmp, "empty"));
        _ = Directory.CreateDirectory(Path.Combine(_tmp, "home"));
        _ = Directory.CreateDirectory(Path.Combine(_tmp, "RWAI"));
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
        if (Directory.Exists(_tmp)) Directory.Delete(_tmp, recursive: true);
    }

    private static bool Posix => !OperatingSystem.IsWindows();

    private RuntimeLayout Layout => new(Path.Combine(_tmp, "RWAI"));

    private string ConfigDirectory => ClaudeCodeManaged.ConfigDirectory(Layout);

    // A machine with no claude of the player's own: an empty PATH and home, and credentials in the parent that must not leak.
    private Dictionary<string, string> Machine => new(StringComparer.Ordinal)
    {
        ["PATH"] = Path.Combine(_tmp, "empty") + Path.PathSeparator + "/usr/bin" + Path.PathSeparator + "/bin",
        ["HOME"] = Path.Combine(_tmp, "home"),
        ["ANTHROPIC_API_KEY"] = "leak",
        ["CLAUDE_CODE_OAUTH_TOKEN"] = "leak",
    };

    private static void WriteScript(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(path, FakeClaude.Replace("\r\n", "\n", StringComparison.Ordinal));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // Puts the fake where the installer puts the real one, with the record the installer writes.
    private string InstallFake()
    {
        var directory = ClaudeCodeManaged.Directory(Layout);
        _ = Directory.CreateDirectory(directory);
        var binary = Path.Combine(directory, "claude");
        WriteScript(binary);
        new ClaudeInstallRecord("2.1.292", "linux-x64", new string('0', 64), new FileInfo(binary).Length, "stable", "now").Save(ClaudeCodeManaged.RecordPath(Layout));
        return binary;
    }

    private string OwnInstall()
    {
        var own = Path.Combine(_tmp, "own");
        _ = Directory.CreateDirectory(own);
        var script = Path.Combine(own, "claude");
        WriteScript(script);
        return script;
    }

    private ClaudeCodeDiscovery Discovery(IReadOnlyDictionary<string, string> env) => new(new ProcessRunner(), env, Layout, "Linux");

    private ClaudeCodeProvider Provider(IReadOnlyDictionary<string, string> env) => new(Layout, new ProcessRunner(), _http, env);

    // This machine may hold a claude in a system directory, which the probe would find first.
    private async Task<bool> HostClaude()
    {
        var seen = await Discovery(Machine).DiscoverAsync(CancellationToken.None);
        return seen.Installed && !seen.Managed;
    }

    private static async Task<ProviderLoginStatusResult> Settled(ClaudeCodeProvider provider, string loginId)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            var polled = await provider.LoginStatusAsync(loginId, CancellationToken.None);
            if (!string.Equals(polled.State, "pending", StringComparison.Ordinal) || DateTime.UtcNow > deadline) return polled;
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task The_managed_copy_answers_when_the_player_has_none_with_its_own_config_directory()
    {
        if (!Posix || await HostClaude()) return;
        Assert.False((await Discovery(Machine).DiscoverAsync(CancellationToken.None)).Installed);

        var binary = InstallFake();
        var found = await Discovery(Machine).DiscoverAsync(CancellationToken.None);
        Assert.Equal(new ClaudeInstallation(binary, "2.1.292", Managed: true, ConfigDirectory: ConfigDirectory), found);

        var seen = await Discovery(Machine).ProbeAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.True(seen.Installation.Managed);
        Assert.False(seen.Auth.LoggedIn);
        var probedEnv = File.ReadAllText(Path.Combine(ConfigDirectory, "env-auth-status"));
        Assert.Contains($"CLAUDE_CONFIG_DIR={ConfigDirectory}", probedEnv, StringComparison.Ordinal);
        Assert.Contains("DISABLE_AUTOUPDATER=1", probedEnv, StringComparison.Ordinal);
        Assert.DoesNotContain("ANTHROPIC_API_KEY", probedEnv, StringComparison.Ordinal);
        Assert.DoesNotContain("CLAUDE_CODE_OAUTH_TOKEN", probedEnv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_players_own_install_comes_before_the_managed_copy_and_runs_without_our_config()
    {
        if (!Posix) return;
        _ = InstallFake();
        var script = OwnInstall();
        var env = Machine;
        env["PATH"] = Path.GetDirectoryName(script)!;

        var found = await Discovery(env).DiscoverAsync(CancellationToken.None);

        Assert.Equal(script, found.Path);
        Assert.False(found.Managed);
        Assert.Equal("", found.ConfigDirectory);
        Assert.False(found.Environment(env).ContainsKey("CLAUDE_CONFIG_DIR"));
    }

    [Fact]
    public async Task The_sign_in_hands_over_the_loopback_page_and_finishes_when_the_browser_returns()
    {
        if (!Posix || await HostClaude()) return;
        _ = InstallFake();
        using var provider = Provider(Machine);
        await provider.StartAsync(CancellationToken.None);
        Assert.True(provider.Status.NeedsLogin);

        var started = await provider.LoginAsync(CancellationToken.None);

        Assert.Equal(Loopback, started.BrowserLink);
        var pending = await provider.LoginStatusAsync(started.LoginId, CancellationToken.None);
        Assert.Equal(("pending", "", 1, Loopback), (pending.State, pending.Error, pending.Leg, pending.BrowserLink));
        var again = await provider.LoginAsync(CancellationToken.None);
        Assert.Equal(started, again);

        File.WriteAllText(Path.Combine(ConfigDirectory, "browser-came-back"), "");
        var done = await Settled(provider, started.LoginId);

        Assert.Equal(("done", ""), (done.State, done.Error));
        var status = provider.Status;
        Assert.True(status.Ready);
        Assert.Equal("player@example.com", status.Account);
        Assert.False(status.NeedsLogin);
        var loginEnv = File.ReadAllText(Path.Combine(ConfigDirectory, "env-auth-login"));
        Assert.Contains($"CLAUDE_CONFIG_DIR={ConfigDirectory}", loginEnv, StringComparison.Ordinal);
        Assert.DoesNotContain("ANTHROPIC_API_KEY", loginEnv, StringComparison.Ordinal);

        Assert.True((await provider.LogoutAsync(CancellationToken.None)).Revoked);
        Assert.False(provider.Status.Ready);
    }

    [Fact]
    public async Task A_refused_sign_in_fails_with_what_the_cli_said_and_a_cancel_ends_the_child()
    {
        if (!Posix || await HostClaude()) return;
        _ = InstallFake();
        using var provider = Provider(Machine);
        await provider.StartAsync(CancellationToken.None);

        var first = await provider.LoginAsync(CancellationToken.None);
        File.WriteAllText(Path.Combine(ConfigDirectory, "browser-refused"), "");
        var failed = await Settled(provider, first.LoginId);
        Assert.Equal("failed", failed.State);
        Assert.Contains("exited 1", failed.Error, StringComparison.Ordinal);
        Assert.Contains("access denied", failed.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", failed.Error, StringComparison.Ordinal);
        File.Delete(Path.Combine(ConfigDirectory, "browser-refused"));

        var second = await provider.LoginAsync(CancellationToken.None);
        Assert.NotEqual(first.LoginId, second.LoginId);
        await provider.LoginCancelAsync(second.LoginId, CancellationToken.None);
        var gone = await Assert.ThrowsAsync<ProviderException>(() => provider.LoginStatusAsync(second.LoginId, CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.UnknownLogin, gone.Code);
    }

    [Fact]
    public async Task Without_a_copy_the_sign_in_is_refused_and_the_players_own_install_is_not_signed_out()
    {
        if (!Posix || await HostClaude()) return;
        using var provider = Provider(Machine);
        await provider.StartAsync(CancellationToken.None);
        var refused = await Assert.ThrowsAsync<ProviderException>(() => provider.LoginAsync(CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NotInstalled, refused.Code);

        var script = OwnInstall();
        var env = Machine;
        env["PATH"] = Path.GetDirectoryName(script)!;
        using var theirs = Provider(env);
        await theirs.StartAsync(CancellationToken.None);
        var kept = await Assert.ThrowsAsync<ProviderException>(() => theirs.LogoutAsync(CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NotManaged, kept.Code);
    }

    [Fact]
    public async Task Uninstall_signs_the_copy_out_then_removes_it_and_its_config()
    {
        if (!Posix || await HostClaude()) return;
        _ = InstallFake();
        _ = Directory.CreateDirectory(ConfigDirectory);
        File.WriteAllText(Path.Combine(ConfigDirectory, "signed-in"), "");
        var scratch = ClaudeCodeManaged.LoginDirectory(Layout);
        _ = Directory.CreateDirectory(scratch);
        File.WriteAllText(Path.Combine(scratch, ClaudeCodeLogin.UrlFile), "https://example\n");
        using var provider = Provider(Machine);
        await provider.StartAsync(CancellationToken.None);
        Assert.True(provider.Status.Ready);

        var done = await provider.UninstallAsync(CancellationToken.None);

        Assert.True(done.SignedOut);
        Assert.False(Directory.Exists(ClaudeCodeManaged.Directory(Layout)));
        Assert.False(Directory.Exists(ConfigDirectory));
        Assert.False(Directory.Exists(scratch));
        Assert.True(Directory.Exists(ClaudeCodeManaged.WorkingDirectory(Layout)), "the requests' working directory stays");
        var status = provider.Status;
        Assert.False(status.Ready);
        Assert.False(status.NeedsLogin);
        Assert.Equal(ProviderLimit.Unavailable, status.Limit);
        Assert.False(done.Account.Installed);
        Assert.False(done.Account.Managed);
        Assert.False(done.Account.SignedIn);
        var gone = await Assert.ThrowsAsync<ProviderException>(() => provider.UninstallAsync(CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NotManaged, gone.Code);
    }

    [Fact]
    public async Task Uninstall_leaves_the_players_own_install_and_their_home_alone()
    {
        if (!Posix) return;
        _ = InstallFake();
        var script = OwnInstall();
        var homeConfig = Path.Combine(_tmp, "home", ".claude");
        _ = Directory.CreateDirectory(homeConfig);
        File.WriteAllText(Path.Combine(homeConfig, "signed-in"), "");
        var theirs = Machine;
        theirs["PATH"] = Path.GetDirectoryName(script)!;

        Assert.True(await ClaudeCodeManaged.RemoveAsync(Layout, new ProcessRunner(), theirs));

        Assert.True(File.Exists(script));
        Assert.Equal(["signed-in"], Directory.GetFiles(homeConfig).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(ClaudeCodeManaged.Directory(Layout)));
        var found = await Discovery(theirs).DiscoverAsync(CancellationToken.None);
        Assert.Equal(script, found.Path);
        Assert.False(found.Managed);
    }

    [Fact]
    public async Task A_cli_that_opens_the_browser_itself_is_waited_for_without_a_page()
    {
        if (OperatingSystem.IsWindows()) return;
        var script = Path.Combine(_tmp, "claude");
        File.WriteAllText(script, "#!/bin/sh\necho 'Opening browser to sign in'\nsleep 5\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var login = new ClaudeCodeLogin(new ProcessRunner(), script, new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin:/bin" }, Path.Combine(_tmp, "login")) { UrlWait = TimeSpan.FromMilliseconds(300) };

        Assert.Equal("", await login.StartAsync(CancellationToken.None));
        Assert.True(login.Running);
        await login.CancelAsync();
        Assert.False(login.Running);
    }

    [Fact]
    public async Task The_browser_helper_writes_its_argument_and_nothing_else()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Path.Combine(_tmp, "it's here");
        var helper = ClaudeCodeLogin.WriteHelper(directory, windows: false);
        const string url = "https://claude.com/a?b=1&c=%3A'quoted'";

        var done = await new ProcessRunner().RunAsync(new ProcessSpec(helper, [url], new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin:/bin" }), Wait, CancellationToken.None);

        Assert.Equal(0, done.ExitCode);
        Assert.Equal(url, File.ReadAllText(Path.Combine(directory, ClaudeCodeLogin.UrlFile)).Trim());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(helper));

        var windows = ClaudeCodeLogin.WriteHelper(Path.Combine(_tmp, "win"), windows: true);
        Assert.Equal("open-url.cmd", Path.GetFileName(windows));
        Assert.Contains("EnableDelayedExpansion", File.ReadAllText(windows), StringComparison.Ordinal);
    }
}
