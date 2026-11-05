using System.ComponentModel;
using System.Text.Json.Nodes;
using AICore.Providers;

namespace AICore.Tests;

public class ClaudeCodeProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rwai-claude-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHttpHandler _handler = new();
    private readonly HttpClient _http;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly Dictionary<string, string> Parent = new(StringComparer.Ordinal) { ["PATH"] = "/usr/bin", ["HOME"] = "/h", ["ANTHROPIC_API_KEY"] = "leak" };
    private const string Refused = "Claude Opus is not available with the Claude Pro plan. If you have updated your subscription plan recently, run /logout and /login for the plan to take effect.";
    private const string RefreshBusy = "Failed to refresh OAuth token: another Claude Code process is refreshing it or exited mid-refresh. This is usually transient; retry in a minute, and if it persists close other Claude Code processes or sign in again";

    public ClaudeCodeProviderTests()
    {
        _http = _handler.CreateClient();
        _ = Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private RuntimeLayout Layout => new(_root);

    private static StructuredRequest Request(string name = "answer", string instructions = "Be brief.", int timeoutSeconds = 0) =>
        new(name, instructions, "Answer.", ReplyShape.Obj(("answer", ReplyShape.Str(1, 10))), SupportedLanguage.English, null, 100, TimeSpan.FromSeconds(timeoutSeconds));

    // A result line as claude -p --output-format json prints it (2.1.301), with fields overridden.
    internal static string Envelope(params (string Key, JsonNode? Value)[] overrides)
    {
        var data = new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["is_error"] = false,
            ["num_turns"] = 2,
            ["duration_ms"] = 2158,
            ["duration_api_ms"] = 1998,
            ["stop_reason"] = "tool_use",
            ["total_cost_usd"] = 0.0394,
            ["usage"] = new JsonObject { ["input_tokens"] = 2, ["cache_creation_input_tokens"] = 1833, ["cache_read_input_tokens"] = 0, ["output_tokens"] = 54 },
            ["modelUsage"] = new JsonObject { ["claude-fable-5-1"] = new JsonObject { ["costUSD"] = 0.0394 } },
            ["api_error_status"] = null,
            ["result"] = """{"answer":"Blue"}""",
            ["structured_output"] = new JsonObject { ["answer"] = "Blue" },
            ["session_id"] = "x",
        };
        foreach (var (key, value) in overrides) data[key] = value;
        return data.ToJsonString() + "\n";
    }

    private static string ErrorEnvelope(string text, int? status = null, string subtype = "error_during_execution") =>
        Envelope(("subtype", subtype), ("is_error", true), ("structured_output", null), ("result", ""), ("errors", new JsonArray(text)), ("api_error_status", status));

    private static ProcessResult Ok() => new(0, Envelope(), "");

    private static ClaudeProbe ReadyProbe(ClaudeAuthStatus? auth = null, ClaudeInstallation? installation = null) =>
        new(installation ?? new ClaudeInstallation("/home/p/.local/bin/claude", "2.1.301"),
            auth ?? new ClaudeAuthStatus(true, "claude.ai", "player@example.com", "max"),
            DateTimeOffset.UtcNow);

    private ClaudeCodeProvider Make(FakeProcessRunner runner, ClaudeProbe? probe = null, Func<CancellationToken, Task<ClaudeProbe>>? probes = null, IReadOnlyDictionary<string, string>? environment = null) =>
        new(Layout, runner, _http, environment ?? Parent, probes ?? (_ => Task.FromResult(probe ?? ReadyProbe())));

    // --- discovery ----------------------------------------------------------------------------------------------

    [Fact]
    public void Candidate_paths_cover_the_installers_places_per_platform()
    {
        var home = Path.Combine(_root, "home");
        var linux = ClaudeCodeDiscovery.CandidatePaths("Linux", new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = home, ["npm_config_prefix"] = "/opt/npm" });
        Assert.Equal([Path.Combine(home, ".local", "bin", "claude"), Path.Combine(home, ".npm-global", "bin", "claude")], linux.Take(2));
        Assert.Contains("/opt/npm/bin/claude", linux);
        Assert.Contains("/opt/homebrew/bin/claude", linux);
        Assert.Contains("/usr/bin/claude", linux);

        _ = Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, ".npmrc"), "prefix=~/.npm-packages\n");
        Assert.Contains(Path.Combine(home, ".npm-packages", "bin", "claude"), ClaudeCodeDiscovery.CandidatePaths("Darwin", new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = home }));

        var windows = ClaudeCodeDiscovery.CandidatePaths("Windows", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["USERPROFILE"] = @"C:\Users\p",
            ["LOCALAPPDATA"] = @"C:\Users\p\AppData\Local",
            ["APPDATA"] = @"C:\Users\p\AppData\Roaming",
        });
        Assert.EndsWith(Path.Combine(".local", "bin", "claude.exe"), windows[0], StringComparison.Ordinal);
        Assert.Contains(windows, name => name.EndsWith(Path.Combine("WinGet", "Links", "claude.exe"), StringComparison.Ordinal));
        Assert.Contains(windows, name => name.EndsWith(Path.Combine("npm", "claude.cmd"), StringComparison.Ordinal));

        var snap = ClaudeCodeDiscovery.CandidatePaths("Linux", new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = Path.Combine(home, "snap"), ["SNAP_REAL_HOME"] = home });
        Assert.Contains(Path.Combine(home, "snap", ".local", "bin", "claude"), snap);
        Assert.Contains(Path.Combine(home, ".local", "bin", "claude"), snap);
    }

    [Fact]
    public async Task Discovery_over_a_fake_path_runs_the_real_program()
    {
        if (OperatingSystem.IsWindows()) return;
        var bin = Path.Combine(_root, "bin");
        _ = Directory.CreateDirectory(bin);
        var script = Path.Combine(bin, "claude");
        File.WriteAllText(script, "#!/bin/sh\nif [ \"$1\" = \"--version\" ]; then echo \"2.1.301 (Claude Code)\"; exit 0; fi\nif [ \"$1\" = \"auth\" ]; then echo '" + FakeProcessRunner.StatusMax + "'; exit 0; fi\nexit 2\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = Path.Combine(_root, "home"), ["PATH"] = bin };

        var seen = await new ClaudeCodeDiscovery(new ProcessRunner(), env, null, "Linux").ProbeAsync(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(new ClaudeInstallation(script, "2.1.301"), seen.Installation);
        Assert.True(seen.Auth.OnSubscription);
        Assert.Equal(("player@example.com", "max"), (seen.Auth.Account, seen.Auth.Subscription));
        Assert.True(seen.Ready);
    }

    [Fact]
    public async Task Discovery_falls_back_to_the_well_known_places_and_reports_the_sandbox()
    {
        var real = Path.Combine(_root, "real");
        var launcher = Path.Combine(real, ".local", "bin", "claude");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
        File.WriteAllText(launcher, "#!/bin/sh\n");
        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = Path.Combine(_root, "snaphome"), ["SNAP_NAME"] = "steam", ["SNAP_REAL_HOME"] = real };

        var refused = new FakeProcessRunner();
        refused.Rules.Add(_ => new Win32Exception(13, "Permission denied"));
        var sandboxed = await new ClaudeCodeDiscovery(refused, env, null, "Linux").DiscoverAsync(CancellationToken.None);
        Assert.False(sandboxed.Installed);
        Assert.True(sandboxed.Sandboxed);
        Assert.Contains("Steam sandbox", sandboxed.Detail, StringComparison.Ordinal);

        var answers = new FakeProcessRunner().Answering();
        var found = await new ClaudeCodeDiscovery(answers, env, null, "Linux").DiscoverAsync(CancellationToken.None);
        Assert.Equal(new ClaudeInstallation(launcher, "2.1.301"), found);

        var missing = await new ClaudeCodeDiscovery(answers, new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = Path.Combine(_root, "nobody") }, null, "Linux").DiscoverAsync(CancellationToken.None);
        Assert.False(missing.Installed);
        Assert.False(missing.Sandboxed);
        Assert.StartsWith("no claude on PATH", missing.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_version_probe_that_fails_names_the_place()
    {
        var bin = Path.Combine(_root, "bin");
        _ = Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "claude"), "");
        var broken = new FakeProcessRunner();
        broken.Rules.Add(_ => new ProcessResult(127, "", "cannot execute binary file"));

        var seen = await new ClaudeCodeDiscovery(broken, new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = _root, ["PATH"] = bin }, null, "Linux").DiscoverAsync(CancellationToken.None);

        Assert.False(seen.Installed);
        Assert.Contains("exit 127", seen.Detail, StringComparison.Ordinal);
        Assert.Contains("cannot execute", seen.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2.1.301 (Claude Code)\n", "2.1.301")]
    [InlineData("2.2.0-beta.1\n", "2.2.0-beta.1")]
    [InlineData("weird", "weird")]
    public void The_version_is_read_from_what_the_cli_prints(string text, string expected) => Assert.Equal(expected, ClaudeCodeDiscovery.ParseVersion(text));

    [Fact]
    public void Auth_status_is_parsed_for_each_sign_in_method()
    {
        var onPlan = ClaudeCodeDiscovery.ParseAuthStatus(FakeProcessRunner.StatusMax, 0);
        Assert.Equal(new ClaudeAuthStatus(true, "claude.ai", "player@example.com", "max"), onPlan);
        Assert.True(onPlan.OnSubscription);
        Assert.Equal("player@example.com", onPlan.Label);

        var withKey = ClaudeCodeDiscovery.ParseAuthStatus(FakeProcessRunner.StatusKey, 0);
        Assert.True(withKey.LoggedIn);
        Assert.False(withKey.OnSubscription);
        Assert.Equal("api_key", withKey.Label);
        Assert.Equal(ClaudeAuthStatus.OffPlanDetail, withKey.Problem);

        var signedOut = ClaudeCodeDiscovery.ParseAuthStatus(FakeProcessRunner.StatusOut, 1);
        Assert.False(signedOut.LoggedIn);
        Assert.Equal("none", signedOut.Method);
        Assert.Equal("", signedOut.Label);

        // a status that says logged in but exits 1 is not trusted; garbage is reported, not raised
        Assert.False(ClaudeCodeDiscovery.ParseAuthStatus(FakeProcessRunner.StatusMax, 1).LoggedIn);
        var garbage = ClaudeCodeDiscovery.ParseAuthStatus("Error: something\n", 1);
        Assert.False(garbage.LoggedIn);
        Assert.Contains("exit 1", garbage.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_account_record_is_the_probe()
    {
        var account = ReadyProbe().Account("claude_cli");
        Assert.Equal(new ProviderAccountWire("claude_cli", true, "player@example.com", "", "", true, "2.1.301", "claude.ai", false, "Claude Code 2.1.301 at /home/p/.local/bin/claude"), account);

        var outside = new ClaudeProbe(new ClaudeInstallation(Sandboxed: true, Detail: "Claude Code is installed on this computer, but the Steam sandbox cannot run it"), new ClaudeAuthStatus(), DateTimeOffset.UtcNow).Account("claude_cli");
        Assert.False(outside.SignedIn);
        Assert.False(outside.Installed);
        Assert.True(outside.Sandboxed);
        Assert.Equal("", outside.Method);
        Assert.Contains("Steam sandbox", outside.Detail, StringComparison.Ordinal);

        var signedOut = ReadyProbe(auth: new ClaudeAuthStatus(false, "none")).Account("claude_cli");
        Assert.True(signedOut.Installed);
        Assert.False(signedOut.SignedIn);
        Assert.Equal("none", signedOut.Method);

        var managed = ReadyProbe(installation: new ClaudeInstallation("/r/bin/claude/claude", "2.1.292", Managed: true, ConfigDirectory: "/r/providers/claude_cli/config")).Account("claude_cli");
        Assert.True(managed.Managed);
        Assert.Equal("the copy RimWorldAI installed, Claude Code 2.1.292", managed.Detail);
    }

    [Fact]
    public async Task The_probe_is_kept_for_a_while_and_taken_again_when_stale()
    {
        var probes = 0;
        var clock = DateTimeOffset.UtcNow;
        var provider = Make(new FakeProcessRunner(), probes: _ =>
        {
            probes++;
            return Task.FromResult(ReadyProbe() with { TakenAt = clock });
        });
        provider = new ClaudeCodeProvider(Layout, new FakeProcessRunner(), _http, Parent, _ =>
        {
            probes++;
            return Task.FromResult(ReadyProbe() with { TakenAt = clock });
        })
        { Now = () => clock };
        await provider.StartAsync(CancellationToken.None);
        Assert.Equal(1, probes);

        clock += TimeSpan.FromSeconds(5);
        _ = await provider.AccountAsync(CancellationToken.None);
        Assert.Equal(1, probes);

        clock += ClaudeCodeDiscovery.ProbeTtl + TimeSpan.FromSeconds(1);
        _ = await provider.AccountAsync(CancellationToken.None);
        Assert.Equal(2, probes);
        provider.Dispose();
    }

    // --- the command line and the environment ---------------------------------------------------------------------

    [Fact]
    public void The_command_forbids_every_tool_and_never_the_forbidden_flags()
    {
        var command = ClaudeCodeCommand.Build(Request(), "");
        Assert.Equal("-p", command[0]);
        var joined = string.Join(' ', command).Replace("--strict-mcp-config", "", StringComparison.Ordinal);
        foreach (var forbidden in new[] { "--bare", "--dangerously-skip-permissions", "bypassPermissions", "--mcp-config", "--continue", "--resume" })
        {
            Assert.DoesNotContain(forbidden, command);
            Assert.DoesNotContain(forbidden, joined, StringComparison.Ordinal);
        }
        foreach (var (flag, value) in new[]
        {
            ("--output-format", "json"), ("--tools", ""), ("--disallowedTools", "mcp__*"), ("--setting-sources", ""),
            ("--max-turns", "3"), ("--permission-mode", "dontAsk"), ("--permission-prompts", "none"), ("--effort", "low"), ("--system-prompt", "Be brief."),
        })
        {
            Assert.Equal(value, command[command.ToList().IndexOf(flag) + 1]);
        }
        Assert.Contains("--strict-mcp-config", command);
        Assert.Contains("--no-session-persistence", command);
        var schema = JsonNode.Parse(command[command.ToList().IndexOf("--json-schema") + 1])!.AsObject();
        Assert.False(schema.ContainsKey("$schema"));
        Assert.True(JsonNode.DeepEquals(Request().Shape.ToSchema()["properties"], schema["properties"]));
        // the prompt travels on stdin, never on the command line
        Assert.DoesNotContain("Answer.", command);
        Assert.DoesNotContain("--model", command);
        Assert.Equal(["--model", "sonnet"], ClaudeCodeCommand.Build(Request(), "sonnet").TakeLast(2));
        Assert.Equal(["--fallback-model", "haiku", "--model", "sonnet"], ClaudeCodeCommand.Build(Request(), "sonnet", "haiku").TakeLast(4));
        Assert.DoesNotContain("--fallback-model", ClaudeCodeCommand.Build(Request(), "sonnet", "sonnet"));
        var plain = ClaudeCodeCommand.Build(Request(instructions: ""), "");
        Assert.Equal(ClaudeCodeCommand.DefaultInstructions, plain[plain.ToList().IndexOf("--system-prompt") + 1]);
    }

    [Fact]
    public void The_environment_carries_no_credential_and_no_claude_variable()
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            ["HOME"] = "/home/p",
            ["ANTHROPIC_API_KEY"] = "sk-ant-secret",
            ["ANTHROPIC_BASE_URL"] = "http://evil",
            ["CLAUDE_CODE_OAUTH_TOKEN"] = "sk-ant-oat01-secret",
            ["CLAUDE_CONFIG_DIR"] = "/elsewhere",
            ["OPENAI_API_KEY"] = "sk-other",
            ["LD_PRELOAD"] = "x.so",
            ["SNAP_REAL_HOME"] = "/home/p",
        };
        var env = ClaudeCodeEnvironment.Clean(parent);
        Assert.DoesNotContain(env.Keys, key => key.StartsWith("ANTHROPIC", StringComparison.Ordinal) || key.StartsWith("CLAUDE", StringComparison.Ordinal));
        Assert.False(env.ContainsKey("OPENAI_API_KEY"));
        Assert.False(env.ContainsKey("LD_PRELOAD"));
        Assert.Equal(("/usr/bin", "/home/p", "/home/p"), (env["PATH"], env["HOME"], env["SNAP_REAL_HOME"]));
        Assert.Equal(("1", "dumb", "1", "1"), (env["DISABLE_AUTOUPDATER"], env["TERM"], env["NO_COLOR"], env["DISABLE_UPDATES"]));
        Assert.Equal("/r/config", ClaudeCodeEnvironment.Clean(parent, "/r/config")["CLAUDE_CONFIG_DIR"]);
    }

    // --- the envelope -----------------------------------------------------------------------------------------------

    [Fact]
    public void The_envelope_is_parsed_with_its_usage_and_model()
    {
        var parsed = ClaudeEnvelope.Parse("some warning line\n" + Envelope());
        Assert.Equal("success", parsed.Subtype);
        Assert.False(parsed.IsError);
        Assert.Equal("""{"answer":"Blue"}""", parsed.Text);
        Assert.Equal("""{"answer":"Blue"}""", parsed.Result);
        Assert.Equal((1835L, 54L, 0L, 0.0394), (parsed.Usage.InputTokens, parsed.Usage.OutputTokens, parsed.Usage.CachedTokens, parsed.CostUsd));
        Assert.Equal(("claude-fable-5-1", 2, 1998), (parsed.Model, parsed.NumTurns, parsed.ApiMs));

        var failed = ClaudeEnvelope.Parse(Envelope(("subtype", "error_max_turns"), ("is_error", true), ("structured_output", null), ("errors", new JsonArray("Reached max turns (3)"))));
        Assert.True(failed.IsError);
        Assert.Equal(["Reached max turns (3)"], failed.Errors);
        Assert.Equal("""{"answer":"Blue"}""", failed.Text);

        var error = Assert.Throws<ProviderException>(() => ClaudeEnvelope.Parse("Error: not logged in\n"));
        Assert.Equal(ProviderErrorCodes.BadReply, error.Code);
    }

    [Theory]
    [InlineData("You've hit your usage limit", null, ClaudeOutcome.Limit)]
    [InlineData("rate_limit_error: Rate limited", null, ClaudeOutcome.Limit)]
    [InlineData("", 429, ClaudeOutcome.Limit)]
    [InlineData("Not logged in. Please run /login", null, ClaudeOutcome.Login)]
    [InlineData("authentication_error: Invalid authentication credentials", 401, ClaudeOutcome.Login)]
    [InlineData("API Error: 529 overloaded_error", null, ClaudeOutcome.Unavailable)]
    [InlineData("", 503, ClaudeOutcome.Unavailable)]
    [InlineData("Reached max turns (3)", null, ClaudeOutcome.Error)]
    [InlineData(RefreshBusy, null, ClaudeOutcome.RefreshBusy)]
    [InlineData("Could not refresh your login because another Claude Code process is refreshing it (or exited mid-refresh) · Try again in a minute; if it keeps happening, close other Claude Code windows or sign in again with /login", 500, ClaudeOutcome.RefreshBusy)]
    [InlineData(Refused, null, ClaudeOutcome.ModelRefused)]
    [InlineData("the reply had 1500 tokens", null, ClaudeOutcome.Error)]
    public void An_outcome_is_classified_by_the_text_and_the_http_status(string text, int? status, ClaudeOutcome expected) =>
        Assert.Equal(expected, ClaudeOutcomes.Classify(text, status));

    // --- the provider -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_signed_in_install_answers_with_the_structured_output()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(Ok());
        var provider = Make(runner);
        var published = new List<ProviderStatus>();
        provider.StatusChanged = published.Add;
        await provider.StartAsync(CancellationToken.None);
        var status = provider.Status;
        Assert.True(status.Ready);
        Assert.Equal("player@example.com", status.Account);
        Assert.False(status.NeedsLogin);
        Assert.True(Directory.Exists(Path.Combine(_root, "providers", "claude_cli")));

        var reply = await provider.CompleteAsync(Request(timeoutSeconds: 42), "Answer.", CancellationToken.None);

        Assert.Equal("""{"answer":"Blue"}""", reply.Text);
        Assert.Equal(1835, reply.Usage.InputTokens);
        Assert.Equal("claude-fable-5-1", reply.Model);
        var launch = Assert.Single(runner.Jobs);
        Assert.Equal("/home/p/.local/bin/claude", launch.FileName);
        Assert.Equal(["--model", "sonnet"], launch.Arguments.TakeLast(2));
        Assert.Equal("Answer.", launch.Stdin);
        Assert.Equal(Path.Combine(_root, "providers", "claude_cli"), launch.WorkingDirectory);
        Assert.False(launch.Environment.ContainsKey("ANTHROPIC_API_KEY"));
        Assert.Equal("/h", launch.Environment["HOME"]);
        status = provider.Status;
        Assert.Equal((1, 1835L, 54L, "claude-fable-5-1"), (status.Requests, status.TokensIn, status.TokensOut, status.Model));
        Assert.Equal([("fast", "haiku"), ("balanced", "sonnet"), ("strong", "opus")], status.TierModels!.Select(t => (Tiers.WireName(t.Tier), t.Model)));
        Assert.Contains(published, s => s.Ready);
        provider.Dispose();
    }

    [Fact]
    public async Task A_model_the_plan_refuses_steps_its_tier_down_for_the_session()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(new ProcessResult(1, ErrorEnvelope(Refused), ""));
        runner.Replies.Enqueue(Ok());
        runner.Replies.Enqueue(Ok());
        var provider = Make(runner);
        await provider.StartAsync(CancellationToken.None);
        var origin = Request("write_origin");

        var reply = await provider.CompleteAsync(origin, "Answer.", CancellationToken.None);

        Assert.Equal("""{"answer":"Blue"}""", reply.Text);
        Assert.Equal(["opus", "sonnet"], runner.Jobs.Select(job => job.Arguments[^1]));
        var status = provider.Status;
        Assert.True(status.Ready);
        Assert.False(status.NeedsLogin);
        Assert.Equal([("fast", "haiku"), ("balanced", "sonnet"), ("strong", "sonnet")], status.TierModels!.Select(t => (Tiers.WireName(t.Tier), t.Model)));
        _ = await provider.CompleteAsync(origin, "Answer.", CancellationToken.None);
        Assert.Equal("sonnet", runner.Jobs[^1].Arguments[^1]);
        // before the refusal Opus fell back to Sonnet within the run; with STRONG on Sonnet it falls back to Haiku
        Assert.Equal(["sonnet", "haiku", "haiku"], runner.Jobs.Select(job => FakeProcessRunner.FlagValue(job, "--fallback-model")));
        Assert.Equal(["opus"], provider.Refused);
        provider.Dispose();
    }

    [Theory]
    [InlineData("converse", "low", null)]
    [InlineData("consolidate", "low", null)]
    [InlineData("translate_texts", "low", null)]
    [InlineData("write_origin", "medium", "sonnet")]
    [InlineData("describe_art", Efforts.DefaultClaudeEffort, "haiku")]
    public async Task Each_job_runs_at_its_effort_with_the_tier_below_as_its_fallback(string job, string effort, string? fallback)
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(Ok());
        var provider = Make(runner);
        await provider.StartAsync(CancellationToken.None);

        _ = await provider.CompleteAsync(Request(job), "Answer.", CancellationToken.None);

        var command = runner.Jobs[0];
        Assert.Equal(effort, FakeProcessRunner.FlagValue(command, "--effort"));
        Assert.Equal(fallback, FakeProcessRunner.FlagValue(command, "--fallback-model"));
        Assert.DoesNotContain("fable", command.Arguments);
        Assert.DoesNotContain("best", command.Arguments);
        provider.Dispose();
    }

    [Fact]
    public void An_effort_the_cli_does_not_take_asks_for_the_least()
    {
        Assert.Equal("medium", ClaudeCodeCommand.EffortFor("write_origin"));
        Assert.Equal("low", ClaudeCodeCommand.EffortFor("converse"));
        Assert.Equal(Efforts.DefaultClaudeEffort, ClaudeCodeCommand.EffortFor("describe_art"));
        Assert.Equal("low", ClaudeCodeCommand.Efforts[0]);
    }

    [Fact]
    public async Task A_refused_fastest_model_is_an_error()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(new ProcessResult(1, ErrorEnvelope(Refused), ""));
        var provider = Make(runner);
        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request("converse"), "Answer.", CancellationToken.None));

        Assert.Equal("model_refused", error.Code);
        _ = Assert.Single(runner.Jobs);
        provider.Dispose();
    }

    [Fact]
    public async Task A_reply_off_the_schema_is_asked_for_once_more_through_validation()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(new ProcessResult(0, Envelope(("structured_output", new JsonObject { ["answer"] = "far too long an answer" }), ("result", "x")), ""));
        runner.Replies.Enqueue(new ProcessResult(0, Envelope(("structured_output", new JsonObject { ["answer"] = "ok" }), ("result", "x")), ""));
        var provider = Make(runner);
        await provider.StartAsync(CancellationToken.None);

        var reply = await Validation.OnceAsync(provider, Request(), Validation.DefaultRetryFrame, CancellationToken.None);

        Assert.Equal("""{"answer":"ok"}""", reply.Text);
        Assert.Equal(2, runner.Jobs.Count);
        Assert.Contains("did not fit", runner.Jobs[1].Stdin, StringComparison.Ordinal);
        // a success without structured output falls to the text, which the validator judges
        runner.Replies.Enqueue(new ProcessResult(0, Envelope(("structured_output", null), ("result", """{"answer":"text"}""")), ""));
        reply = await Validation.OnceAsync(provider, Request(), Validation.DefaultRetryFrame, CancellationToken.None);
        Assert.Equal("""{"answer":"text"}""", reply.Text);
        provider.Dispose();
    }

    [Fact]
    public async Task A_usage_limit_stops_the_provider_with_the_message()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(new ProcessResult(1, ErrorEnvelope("You've hit your usage limit. Resets at 3pm.", 429), ""));
        var provider = Make(runner);
        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));

        Assert.Equal(("error_during_execution", 429), (error.Code, error.HttpStatus));
        Assert.True(JobGate.IsThrottle(error, provider.Status));
        var status = provider.Status;
        Assert.Equal(ProviderLimit.PlanCap, status.Limit);
        Assert.Contains("usage limit", status.LimitDetail, StringComparison.Ordinal);
        Assert.Equal(1, status.Requests);

        // the next good answer clears the limit
        runner.Replies.Enqueue(Ok());
        _ = await provider.CompleteAsync(Request(), "Answer.", CancellationToken.None);
        Assert.Equal(ProviderLimit.Ok, provider.Status.Limit);
        provider.Dispose();
    }

    [Fact]
    public async Task A_signed_out_cli_asks_for_a_sign_in_and_is_probed_again()
    {
        var probes = new Queue<ClaudeProbe>([ReadyProbe(), ReadyProbe(auth: new ClaudeAuthStatus(false, "none"))]);
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(new ProcessResult(1, "", "Not logged in · Please run /login\n"));
        var provider = Make(runner, probes: _ => Task.FromResult(probes.Dequeue()));
        var readiness = new List<bool>();
        provider.StatusChanged = s => readiness.Add(s.Ready);
        await provider.StartAsync(CancellationToken.None);
        Assert.True(provider.Status.Ready);

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));

        Assert.Equal("login", error.Code);
        var status = provider.Status;
        Assert.False(status.Ready);
        Assert.True(status.NeedsLogin);
        Assert.Null(provider.Probe);
        Assert.False(readiness[^1]);
        var again = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NotInstalled, again.Code);
        await provider.RefreshAsync();
        var afterwards = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.SignedOut, afterwards.Code);
        provider.Dispose();
    }

    [Fact]
    public async Task A_timeout_and_an_unrunnable_binary_are_reported()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(new FakeChild());
        runner.Replies.Enqueue(new Win32Exception(2, "No such file"));
        var provider = new ClaudeCodeProvider(Layout, runner, _http, Parent, _ => Task.FromResult(ReadyProbe())) { Grace = TimeSpan.FromMilliseconds(50) };
        await provider.StartAsync(CancellationToken.None);

        var timedOut = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(timeoutSeconds: 1) with { Timeout = TimeSpan.FromMilliseconds(200) }, "Answer.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.Timeout, timedOut.Code);
        Assert.Contains("0s", timedOut.Message, StringComparison.Ordinal);

        var unrunnable = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.Unavailable, unrunnable.Code);
        Assert.Equal(ProviderLimit.Unavailable, provider.Status.Limit);
        provider.Dispose();
    }

    [Fact]
    public async Task Without_an_install_the_provider_reports_it_and_sends_nothing()
    {
        var missing = Make(new FakeProcessRunner(), new ClaudeProbe(new ClaudeInstallation(Detail: "no claude"), new ClaudeAuthStatus(), DateTimeOffset.UtcNow));
        await missing.StartAsync(CancellationToken.None);

        var status = missing.Status;
        Assert.False(status.Ready);
        Assert.False(status.NeedsLogin);
        Assert.Equal(ProviderLimit.Unavailable, status.Limit);
        Assert.Equal("no claude", status.LastError);
        var error = await Assert.ThrowsAsync<ProviderException>(() => missing.CompleteAsync(Request(), "Answer.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NotInstalled, error.Code);
        missing.Dispose();
    }

    [Fact]
    public async Task A_run_pipes_the_prompt_and_bounds_the_wait()
    {
        if (OperatingSystem.IsWindows()) return;
        var runner = new ProcessRunner();
        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin:/bin" };

        var done = await runner.RunAsync(new ProcessSpec("sh", ["-c", "cat; echo err >&2"], env, _root, Stdin: "hello"), Wait, CancellationToken.None);

        Assert.Equal(new ProcessResult(0, "hello\n", "err\n"), done);
        _ = await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(new ProcessSpec("sh", ["-c", "sleep 5"], env, _root, Stdin: ""), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500), CancellationToken.None));
    }

    private static ProcessResult BusyEnvelope() => new(1, Envelope(("subtype", "error_during_execution"), ("is_error", true), ("structured_output", null), ("result", RefreshBusy)), "");

    private ClaudeCodeProvider MakeWaiting(FakeProcessRunner runner, List<TimeSpan> waits, TimeSpan wait, List<int>? probes = null)
    {
        var clock = DateTimeOffset.UtcNow;
        return new ClaudeCodeProvider(Layout, runner, _http, Parent, _ =>
        {
            probes?.Add(1);
            return Task.FromResult(ReadyProbe());
        })
        {
            RefreshWait = () => wait,
            Delay = (seconds, _) =>
            {
                waits.Add(seconds);
                return Task.CompletedTask;
            },
            Now = () => clock,
        };
    }

    [Fact]
    public async Task A_busy_refresh_lock_is_waited_out_once_and_the_request_repeated()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(BusyEnvelope());
        runner.Replies.Enqueue(Ok());
        var waits = new List<TimeSpan>();
        var probes = new List<int>();
        var provider = MakeWaiting(runner, waits, TimeSpan.FromSeconds(20), probes);
        var timeouts = new List<double>();
        runner.Rules.Add(spec =>
        {
            if (FakeProcessRunner.IsJob(spec)) timeouts.Add(0);
            return null;
        });
        await provider.StartAsync(CancellationToken.None);

        var reply = await provider.CompleteAsync(Request(timeoutSeconds: 120), "Answer.", CancellationToken.None);

        Assert.Equal("""{"answer":"Blue"}""", reply.Text);
        Assert.Equal(2, runner.Jobs.Count);
        Assert.Equal([TimeSpan.FromSeconds(20)], waits);
        var status = provider.Status;
        Assert.True(status.Ready);
        Assert.False(status.NeedsLogin);
        Assert.Equal(ProviderLimit.Ok, status.Limit);
        Assert.Single(probes);
        provider.Dispose();
    }

    [Fact]
    public async Task A_refresh_lock_still_busy_after_the_retry_fails_without_a_sign_in()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(BusyEnvelope());
        runner.Replies.Enqueue(new ProcessResult(1, RefreshBusy + "\n", ""));
        var waits = new List<TimeSpan>();
        var provider = MakeWaiting(runner, waits, TimeSpan.FromSeconds(10));
        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));

        Assert.Equal("refresh_busy", error.Code);
        Assert.Equal(2, runner.Jobs.Count);
        Assert.Equal([TimeSpan.FromSeconds(10)], waits);
        var status = provider.Status;
        Assert.True(status.Ready);
        Assert.False(status.NeedsLogin);
        Assert.Equal(ProviderLimit.Ok, status.Limit);
        Assert.Contains("another Claude Code process", status.LastError, StringComparison.Ordinal);
        provider.Dispose();
    }

    [Fact]
    public async Task A_busy_refresh_lock_is_not_waited_for_past_the_budget()
    {
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(BusyEnvelope());
        var waits = new List<TimeSpan>();
        var provider = MakeWaiting(runner, waits, TimeSpan.FromSeconds(25));
        await provider.StartAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(timeoutSeconds: 30), "Answer.", CancellationToken.None));

        Assert.Equal("refresh_busy", error.Code);
        _ = Assert.Single(runner.Jobs);
        Assert.Empty(waits);
        provider.Dispose();
    }

    [Fact]
    public void The_default_refresh_wait_is_jittered_inside_its_range()
    {
        var provider = Make(new FakeProcessRunner());
        for (var i = 0; i < 50; i++)
        {
            var wait = provider.RefreshWait();
            Assert.InRange(wait, ClaudeCodeProvider.RefreshWaitMinimum, ClaudeCodeProvider.RefreshWaitMaximum);
        }
        provider.Dispose();
    }

    [Fact]
    public async Task A_timed_out_request_is_asked_to_stop_then_killed_after_the_grace()
    {
        var asked = new FakeChild(stopsWhenAsked: true);
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(asked);
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var spec = new ProcessSpec("claude", ["-p"], env);

        _ = await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(spec, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(["term"], asked.Signals);

        var stubborn = new FakeChild(stopsWhenAsked: false);
        runner.Replies.Enqueue(stubborn);
        _ = await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(spec, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), CancellationToken.None));
        Assert.Equal(["term", "kill"], stubborn.Signals);

        var cancelled = new FakeChild(stopsWhenAsked: true);
        runner.Replies.Enqueue(cancelled);
        using var stop = new CancellationTokenSource();
        var run = runner.RunAsync(spec, Wait, TimeSpan.FromSeconds(1), stop.Token);
        await stop.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(["term"], cancelled.Signals);
    }

    [Fact]
    public async Task A_timed_out_shell_gets_sigterm_and_a_grace_period()
    {
        if (OperatingSystem.IsWindows()) return;
        var runner = new ProcessRunner();
        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["PATH"] = "/usr/bin:/bin" };
        var marker = Path.Combine(_root, "termed");
        var started = DateTime.UtcNow;

        _ = await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(new ProcessSpec("sh", ["-c", $"trap 'echo done > {marker}; exit 0' TERM; while :; do sleep 0.05; done"], env, _root, Stdin: ""), TimeSpan.FromMilliseconds(300), ProcessRunning.DefaultGrace, CancellationToken.None));

        Assert.Equal("done", File.ReadAllText(marker).Trim());
        Assert.True(DateTime.UtcNow - started < ProcessRunning.DefaultGrace);

        started = DateTime.UtcNow;
        _ = await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(new ProcessSpec("sh", ["-c", "trap '' TERM; while :; do sleep 0.05; done"], env, _root, Stdin: ""), TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(300), CancellationToken.None));
        var elapsed = DateTime.UtcNow - started;
        Assert.InRange(elapsed.TotalSeconds, 0.45, 3);
    }

    // --- only a Claude plan ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("api_key")]
    [InlineData("api_key_helper")]
    [InlineData("oauth_token")]
    [InlineData("third_party")]
    public async Task A_login_that_is_not_a_claude_plan_needs_a_sign_in_and_sends_nothing(string method)
    {
        var offPlan = ReadyProbe(auth: new ClaudeAuthStatus(true, method));
        Assert.False(offPlan.Ready);
        Assert.Equal(ClaudeAuthStatus.OffPlanDetail, offPlan.Auth.Problem);
        var runner = new FakeProcessRunner();
        var provider = Make(runner, offPlan);
        await provider.StartAsync(CancellationToken.None);

        var status = provider.Status;
        Assert.False(status.Ready);
        Assert.True(status.NeedsLogin);
        Assert.Equal(ClaudeAuthStatus.OffPlanDetail, status.LastError);
        Assert.Equal(ProviderLimit.Ok, status.Limit);
        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NotOnPlan, error.Code);
        Assert.Empty(runner.Jobs);
        var record = await provider.AccountAsync(CancellationToken.None);
        Assert.False(record.SignedIn);
        Assert.True(record.Installed);
        Assert.Equal(method, record.Method);
        Assert.Equal(ClaudeAuthStatus.OffPlanDetail, record.Detail);
        provider.Dispose();
    }

    [Fact]
    public async Task A_run_gets_no_anthropic_or_claude_variable_from_the_parent()
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            ["HOME"] = "/h",
            ["ANTHROPIC_API_KEY"] = "sk-ant-leak",
            ["ANTHROPIC_BASE_URL"] = "https://proxy.example",
            ["CLAUDE_CODE_OAUTH_TOKEN"] = "leak",
            ["CLAUDE_CONFIG_DIR"] = "/elsewhere",
            ["CLAUDE_CODE_USE_BEDROCK"] = "1",
        };
        foreach (var (install, allowed) in new[]
        {
            (new ClaudeInstallation("/home/p/.local/bin/claude", "2.1.301"), new Dictionary<string, string>(StringComparer.Ordinal)),
            (new ClaudeInstallation("/r/bin/claude/claude", "2.1.301", Managed: true, ConfigDirectory: "/r/providers/claude_cli/config"), new Dictionary<string, string>(StringComparer.Ordinal) { ["CLAUDE_CONFIG_DIR"] = "/r/providers/claude_cli/config" }),
        })
        {
            var runner = new FakeProcessRunner();
            runner.Replies.Enqueue(Ok());
            var provider = Make(runner, ReadyProbe(installation: install), environment: parent);
            await provider.StartAsync(CancellationToken.None);
            _ = await provider.CompleteAsync(Request(), "Answer.", CancellationToken.None);
            var launch = runner.Jobs[0];
            var credentialLike = launch.Environment.Where(kv => kv.Key.StartsWith("ANTHROPIC_", StringComparison.Ordinal) || kv.Key.StartsWith("CLAUDE_", StringComparison.Ordinal)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            Assert.Equal(allowed, credentialLike);
            Assert.Equal("/h", launch.Environment["HOME"]);
            Assert.Equal("", FakeProcessRunner.FlagValue(launch, "--setting-sources"));
            provider.Dispose();
        }
    }

    // --- uninstalling the managed copy --------------------------------------------------------------------------------

    // A managed copy's files as the installer leaves them, plus its config directory with a login in it.
    private string ManagedCopy()
    {
        var directory = ClaudeCodeManaged.Directory(Layout);
        _ = Directory.CreateDirectory(directory);
        var binary = Path.Combine(directory, "claude");
        File.WriteAllBytes(binary, "binary"u8.ToArray());
        new ClaudeInstallRecord("2.1.292", "linux-x64", new string('0', 64), 6, "stable", "now").Save(ClaudeCodeManaged.RecordPath(Layout));
        var configDirectory = ClaudeCodeManaged.ConfigDirectory(Layout);
        _ = Directory.CreateDirectory(configDirectory);
        File.WriteAllText(Path.Combine(configDirectory, ".credentials.json"), "never read");
        return binary;
    }

    [Fact]
    public async Task Remove_managed_logs_the_copy_out_with_its_own_config_then_deletes_it()
    {
        var binary = ManagedCopy();
        var runner = new FakeProcessRunner().Answering();
        var env = new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = "/h", ["CLAUDE_CONFIG_DIR"] = "/theirs" };

        Assert.True(await ClaudeCodeManaged.RemoveAsync(Layout, runner, env));

        var logout = Assert.Single(runner.Launches);
        Assert.Equal(binary, logout.FileName);
        Assert.Equal(["auth", "logout"], logout.Arguments);
        Assert.Equal(ClaudeCodeManaged.ConfigDirectory(Layout), logout.Environment["CLAUDE_CONFIG_DIR"]);
        Assert.False(Directory.Exists(Path.GetDirectoryName(binary)));
        Assert.False(Directory.Exists(ClaudeCodeManaged.ConfigDirectory(Layout)));
        var gone = await Assert.ThrowsAsync<ProviderException>(() => ClaudeCodeManaged.RemoveAsync(Layout, runner, env));
        Assert.Equal(ProviderErrorCodes.NotManaged, gone.Code);
    }

    [Fact]
    public async Task A_logout_that_fails_still_uninstalls_and_a_held_file_is_tried_again()
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = ManagedCopy();
        var bin = Layout.Bin;
        var writable = File.GetUnixFileMode(bin);
        // a bin/ nobody may write to holds bin/claude/ the way a locked program does on Windows
        File.SetUnixFileMode(bin, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var waits = new List<TimeSpan>();
        Task Release(TimeSpan wait)
        {
            waits.Add(wait);
            if (waits.Count == 2 && !OperatingSystem.IsWindows()) File.SetUnixFileMode(bin, writable);
            return Task.CompletedTask;
        }

        Assert.False(await ClaudeCodeManaged.RemoveAsync(Layout, new FakeProcessRunner().Answering(logoutExit: 1), new Dictionary<string, string>(StringComparer.Ordinal), Release));

        Assert.False(Directory.Exists(Path.GetDirectoryName(binary)));
        Assert.Equal([ClaudeCodeManaged.RemoveRetry, ClaudeCodeManaged.RemoveRetry], waits);

        _ = ManagedCopy();
        File.SetUnixFileMode(bin, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var stuck = await Assert.ThrowsAsync<ProviderException>(() => ClaudeCodeManaged.RemoveAsync(Layout, new FakeProcessRunner().Answering(), new Dictionary<string, string>(StringComparer.Ordinal), _ => Task.CompletedTask));
            Assert.Equal(ProviderErrorCodes.InUse, stuck.Code);
            Assert.Contains("could not remove", stuck.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(bin, writable);
        }
    }

    [Fact]
    public async Task A_linked_directory_is_unlinked_and_what_it_points_to_is_kept()
    {
        if (OperatingSystem.IsWindows()) return;
        var elsewhere = Path.Combine(_root, "elsewhere");
        _ = Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "keep"), "theirs");
        var layout = new RuntimeLayout(Path.Combine(_root, "RWAI"));
        _ = Directory.CreateDirectory(layout.Bin);
        _ = Directory.CreateSymbolicLink(ClaudeCodeManaged.Directory(layout), elsewhere);

        _ = await ClaudeCodeManaged.RemoveAsync(layout, new FakeProcessRunner().Answering(), new Dictionary<string, string>(StringComparer.Ordinal));

        Assert.False(Directory.Exists(ClaudeCodeManaged.Directory(layout)));
        Assert.Null(new FileInfo(ClaudeCodeManaged.Directory(layout)).LinkTarget);
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(elsewhere, "keep")));
    }

    [Fact]
    public async Task Uninstall_cancels_a_running_request_and_holds_new_ones_off_until_it_is_done()
    {
        var binary = ManagedCopy();
        var install = new ClaudeInstallation(binary, "2.1.292", Managed: true, ConfigDirectory: ClaudeCodeManaged.ConfigDirectory(Layout));
        var probes = new Queue<ClaudeProbe>([ReadyProbe(installation: install), new ClaudeProbe(new ClaudeInstallation(Detail: "no claude"), new ClaudeAuthStatus(), DateTimeOffset.UtcNow)]);
        var forever = new FakeChild(stopsWhenAsked: true);
        var runner = new FakeProcessRunner().Answering();
        runner.Replies.Enqueue(forever);
        var provider = Make(runner, probes: _ => Task.FromResult(probes.Count == 1 ? probes.Peek() : probes.Dequeue()));
        var readiness = new List<bool>();
        provider.StatusChanged = s => readiness.Add(s.Ready);
        await provider.StartAsync(CancellationToken.None);
        var answering = provider.CompleteAsync(Request(), "Answer.", CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => runner.Jobs.Count == 1, Wait));

        var done = await provider.UninstallAsync(CancellationToken.None);

        Assert.True(done.SignedOut);
        Assert.Equal(["term"], forever.Signals);
        Assert.Contains(runner.Launches, spec => FakeProcessRunner.Is(spec, "auth", "logout"));
        var cut = await Assert.ThrowsAsync<ProviderException>(() => answering);
        Assert.Equal(ProviderErrorCodes.NotInstalled, cut.Code);
        Assert.False(Directory.Exists(Path.GetDirectoryName(binary)));
        Assert.False(readiness[^1]);
        var status = provider.Status;
        Assert.False(status.Ready);
        Assert.Equal(ProviderLimit.Unavailable, status.Limit);
        Assert.False(done.Account.Installed);
        var after = await Assert.ThrowsAsync<ProviderException>(() => provider.CompleteAsync(Request(), "Answer.", CancellationToken.None));
        Assert.Equal(ProviderErrorCodes.NotInstalled, after.Code);
        provider.Dispose();
    }

    [Fact]
    public async Task A_cancelled_caller_is_still_cancelled_while_no_uninstall_runs()
    {
        var forever = new FakeChild(stopsWhenAsked: true);
        var runner = new FakeProcessRunner();
        runner.Replies.Enqueue(forever);
        var provider = Make(runner);
        await provider.StartAsync(CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var answering = provider.CompleteAsync(Request(), "Answer.", stop.Token);
        Assert.True(SpinWait.SpinUntil(() => runner.Jobs.Count == 1, Wait));

        await stop.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answering);
        Assert.Equal(["term"], forever.Signals);
        provider.Dispose();
    }
}
