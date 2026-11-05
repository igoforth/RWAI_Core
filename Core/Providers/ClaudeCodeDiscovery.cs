using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AICore.Providers;

// Where the player's claude is and what version it reports; Path is empty when none runs. Sandboxed says a
// launcher exists in the real home but this process cannot run it, which is the Steam snap on Linux: the game runs
// inside it, the player's install sits outside. Managed marks the copy RimWorldAI installed under RWAI/bin/claude/,
// which keeps its login in its own config directory.
public sealed record ClaudeInstallation(
    string Path = "",
    string Version = "",
    bool Sandboxed = false,
    string Detail = "",
    bool Managed = false,
    string ConfigDirectory = "")
{
    public bool Installed => Path.Length > 0;

    // The environment this copy runs with: the managed copy gets its own config directory.
    public IReadOnlyDictionary<string, string> Environment(IReadOnlyDictionary<string, string> parent) => ClaudeCodeEnvironment.Clean(parent, ConfigDirectory);
}

// claude auth status: Method is one of none, claude.ai, oauth_token, api_key, api_key_helper and third_party as
// the CLI names them; Subscription the plan's type on a claude.ai login (pro, max, ...); Account the email when the
// CLI reports one.
public sealed record ClaudeAuthStatus(bool LoggedIn = false, string Method = "none", string Account = "", string Subscription = "", string Detail = "")
{
    // The sign-in method the CLI reports for a Claude plan, the only one RimWorldAI uses; the others bill elsewhere.
    public const string SubscriptionMethod = "claude.ai";

    public const string OffPlanDetail = "Claude Code is signed in with an API key; RimWorldAI uses only a Claude plan. Sign in with your plan.";

    public bool OnSubscription => LoggedIn && string.Equals(Method, SubscriptionMethod, StringComparison.Ordinal);

    // What stands between this sign-in and a request: the probe's own words, else a login that is not a Claude
    // plan; empty when it can be used.
    public string Problem => Detail.Length > 0 ? Detail : LoggedIn && !OnSubscription ? OffPlanDetail : "";

    // The account as the row shows it: the email, else the sign-in method the CLI named.
    public string Label => !LoggedIn ? "" : Account.Length > 0 ? Account : Method;
}

// One look at the machine: the install and the sign-in, taken together and kept for ClaudeCodeDiscovery.ProbeTtl.
public sealed record ClaudeProbe(ClaudeInstallation Installation, ClaudeAuthStatus Auth, DateTimeOffset TakenAt)
{
    // Installed and signed in with a Claude plan; any other sign-in would bill elsewhere and is never used.
    public bool Ready => Installation.Installed && Auth.OnSubscription;

    public bool Stale(DateTimeOffset now) => now - TakenAt > ClaudeCodeDiscovery.ProbeTtl;

    // The detail line: the sign-in's problem, else which copy answers, else why none runs.
    public string Detail => Installation.Installed ? (Auth.Problem.Length > 0 ? Auth.Problem : WhichCopy) : Installation.Detail;

    private string WhichCopy => Installation.Managed
        ? $"the copy RimWorldAI installed, Claude Code {Installation.Version}"
        : $"Claude Code {Installation.Version} at {Installation.Path}";

    // What the settings UI knows of this machine, in the account record's shape.
    public ProviderAccountWire Account(string name) => new(
        name,
        Ready,
        Auth.Label,
        "",
        "",
        Installation.Installed,
        Installation.Version,
        Installation.Installed ? Auth.Method : "",
        Installation.Sandboxed,
        Detail,
        Installation.Managed);
}

// The environment the CLI gets: an allow-list from the parent's (what it needs to find its install, its login
// and a temp dir), never a credential variable (no ANTHROPIC_*, no CLAUDE_*), no colour and no self-update from
// our runs. CLAUDE_CONFIG_DIR is set by us for the managed copy only, never taken from the parent.
public static class ClaudeCodeEnvironment
{
    public const string ConfigDirVariable = "CLAUDE_CONFIG_DIR";

    public static IReadOnlySet<string> Keep { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "PATH", "HOME", "USER", "LOGNAME", "SHELL", "LANG", "LC_ALL", "LC_CTYPE", "TMPDIR", "TEMP", "TMP",
        "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_RUNTIME_DIR", "DBUS_SESSION_BUS_ADDRESS",
        "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "PROGRAMFILES", "PROGRAMDATA",
        "SYSTEMROOT", "SYSTEMDRIVE", "COMSPEC", "PATHEXT", "WINDIR",
        "SNAP", "SNAP_NAME", "SNAP_REAL_HOME",
    };

    private static readonly string[] NeverPrefixes = ["ANTHROPIC_", "CLAUDE_"];

    public static IReadOnlyDictionary<string, string> Clean(IReadOnlyDictionary<string, string> parent, string configDirectory = "")
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(configDirectory);
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in parent)
        {
            if (!Keep.Contains(key) || NeverPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal))) continue;
            env[key] = value;
        }
        env["TERM"] = "dumb";
        env["NO_COLOR"] = "1";
        env["DISABLE_AUTOUPDATER"] = "1";
        env["DISABLE_UPDATES"] = "1";
        if (configDirectory.Length > 0) env[ConfigDirVariable] = configDirectory;
        return env;
    }

    // This process's environment as a read-only map.
    public static IReadOnlyDictionary<string, string> Parent()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value) env[key] = value;
        }
        return env;
    }

    // The operating system as the installers name it.
    public static string SystemName => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Darwin" : "Linux";
}

// The first claude that runs, by the environment's PATH then the well-known places, with its version, else the copy
// RimWorldAI installed; then what claude auth status says of its sign-in. Probing runs the program itself
// (--version, auth status): nothing is read from ~/.claude or the managed copy's config directory.
public sealed class ClaudeCodeDiscovery(IProcessRunner runner, IReadOnlyDictionary<string, string> environment, RuntimeLayout? layout, string? system = null)
{
    public const string Executable = "claude";
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ProbeTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex VersionPattern = new(@"\d+\.\d+\.\d+[\w.-]*", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);
    private readonly string system = system ?? ClaudeCodeEnvironment.SystemName;

    // Where the installers put claude when it is not on this process's PATH (a game launched from a desktop has a
    // short one): the native launcher under ~/.local/bin, the npm global bin, the package managers' bins, and on
    // the Steam snap the same places in the real home.
    public static IReadOnlyList<string> CandidatePaths(string system, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(environment);
        var homes = new List<string> { Get(environment, "USERPROFILE") ?? Get(environment, "HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        if (Get(environment, "SNAP_REAL_HOME") is { } realHome && !homes.Contains(realHome, StringComparer.Ordinal)) homes.Add(realHome);
        var found = new List<string>();
        foreach (var home in homes)
        {
            string[] names;
            List<string> dirs;
            if (string.Equals(system, "Windows", StringComparison.Ordinal))
            {
                names = ["claude.exe", "claude.cmd"];
                var local = Get(environment, "LOCALAPPDATA") ?? Path.Combine(home, "AppData", "Local");
                var roaming = Get(environment, "APPDATA") ?? Path.Combine(home, "AppData", "Roaming");
                dirs = [Path.Combine(home, ".local", "bin"), Path.Combine(local, "Microsoft", "WinGet", "Links"), Path.Combine(roaming, "npm"), Path.Combine(local, "Programs", "claude")];
            }
            else
            {
                names = ["claude"];
                dirs = [Path.Combine(home, ".local", "bin"), Path.Combine(home, ".npm-global", "bin")];
                if (NpmPrefix(home, environment) is { } prefix) dirs.Add(Path.Combine(prefix, "bin"));
                dirs.AddRange(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/home/linuxbrew/.linuxbrew/bin"]);
            }
            foreach (var directory in dirs)
                foreach (var name in names)
                {
                    var candidate = Path.Combine(directory, name);
                    if (!found.Contains(candidate, StringComparer.Ordinal)) found.Add(candidate);
                }
        }
        return found;
    }

    private static string? Get(IReadOnlyDictionary<string, string> environment, string key) =>
        environment.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

    // npm's global prefix from the environment or ~/.npmrc; its bin holds a global install.
    private static string? NpmPrefix(string home, IReadOnlyDictionary<string, string> environment)
    {
        foreach (var key in new[] { "NPM_CONFIG_PREFIX", "npm_config_prefix" })
            if (Get(environment, key) is { } set) return ExpandHome(set, home);
        try
        {
            var npmrc = Path.Combine(home, ".npmrc");
            if (!File.Exists(npmrc)) return null;
            foreach (var line in File.ReadAllLines(npmrc))
            {
                var split = line.IndexOf('=', StringComparison.Ordinal);
                if (split < 0) continue;
                if (string.Equals(line[..split].Trim(), "prefix", StringComparison.Ordinal) && line[(split + 1)..].Trim() is { Length: > 0 } value) return ExpandHome(value, home);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // an unreadable .npmrc names no prefix
        }
        return null;
    }

    private static string ExpandHome(string path, string home) =>
        path.StartsWith("~/", StringComparison.Ordinal) || string.Equals(path, "~", StringComparison.Ordinal) ? Path.Combine(home, path.Length > 2 ? path[2..] : "") : path;

    // The program on the environment's PATH, by the system's own rules.
    public static string? Which(string name, IReadOnlyDictionary<string, string> environment, string system)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(system);
        var path = Get(environment, "PATH");
        if (path is null) return null;
        var windows = string.Equals(system, "Windows", StringComparison.Ordinal);
        var extensions = windows ? (Get(environment, "PATHEXT") ?? ".EXE;.CMD;.BAT;.COM").Split(';', StringSplitOptions.RemoveEmptyEntries) : [""];
        foreach (var directory in path.Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries))
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory, name + extension);
                if (File.Exists(candidate)) return candidate;
            }
        return null;
    }

    // "2.1.301 (Claude Code)" -> "2.1.301".
    public static string ParseVersion(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = VersionPattern.Match(text);
        return found.Success ? found.Value : text.Trim();
    }

    // The status JSON; a logged-out CLI exits 1 and may still print the JSON.
    public static ClaudeAuthStatus ParseAuthStatus(string stdout, int exitCode)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        var trimmed = stdout.Trim();
        var line = trimmed.StartsWith('{') ? trimmed : stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith('{')) ?? "";
        JsonNode? parsed;
        try
        {
            parsed = line.Length > 0 ? JsonNode.Parse(line) : null;
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null) return new ClaudeAuthStatus(Detail: $"claude auth status answered exit {exitCode}: {Clip(trimmed, 200)}");
        if (parsed is not JsonObject data) return new ClaudeAuthStatus(Detail: "claude auth status answered no object");
        return new ClaudeAuthStatus(
            LoggedIn: data["loggedIn"] is JsonValue flag && flag.GetValueKind() == JsonValueKind.True && exitCode == 0,
            Method: Text(data["authMethod"]) is { Length: > 0 } method ? method : "none",
            Account: Text(data["email"]) ?? "",
            Subscription: Text(data["subscriptionType"]) ?? "");
    }

    internal static string? Text(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    internal static string Clip(string text, int length) => text.Length <= length ? text : text[..length];

    // The first claude that runs (the player's own install comes first: it is the one they signed in to), else
    // the managed copy; the places that held one that would not run are named in Detail, and one in the snap's
    // real home marks Sandboxed when no copy runs at all.
    public async Task<ClaudeInstallation> DiscoverAsync(CancellationToken token)
    {
        var candidates = new List<string>();
        if (Which(Executable, environment, system) is { } onPath) candidates.Add(onPath);
        foreach (var path in CandidatePaths(system, environment))
            if (!candidates.Contains(path, StringComparer.Ordinal)) candidates.Add(path);
        var failures = new List<string>();
        var sandboxed = false;
        var realHome = Get(environment, "SNAP_REAL_HOME");
        var clean = ClaudeCodeEnvironment.Clean(environment);
        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate) && new FileInfo(candidate).LinkTarget is null) continue;
            var (version, failure) = await VersionAsync(candidate, clean, token).ConfigureAwait(false);
            if (failure is null) return new ClaudeInstallation(candidate, version, Detail: string.Join("; ", failures));
            failures.Add(failure);
            if (realHome is not null && candidate.StartsWith(realHome, StringComparison.Ordinal) && failure.Contains(CouldNotRun, StringComparison.Ordinal)) sandboxed = true;
        }
        if (layout is not null && await FindManagedAsync(failures, token).ConfigureAwait(false) is { } managed) return managed;
        var detail = sandboxed
            ? "Claude Code is installed on this computer, but the Steam sandbox cannot run it"
            : failures.Count > 0 ? string.Join("; ", failures) : "no claude on PATH or in " + string.Join(", ", candidates.Take(4).Select(c => Path.GetDirectoryName(c) ?? c));
        return new ClaudeInstallation(Sandboxed: sandboxed, Detail: detail);
    }

    private const string CouldNotRun = "could not run";

    // The version a candidate prints, or why it would not run.
    private async Task<(string Version, string? Failure)> VersionAsync(string candidate, IReadOnlyDictionary<string, string> env, CancellationToken token)
    {
        try
        {
            var done = await runner.RunAsync(new ProcessSpec(candidate, ["--version"], env), ProbeTimeout, token).ConfigureAwait(false);
            return done.ExitCode == 0
                ? (ParseVersion(done.Stdout), null)
                : ("", $"{candidate}: exit {done.ExitCode} {Clip(done.Stderr.Trim(), 200)}");
        }
        catch (Exception ex) when (ex is TimeoutException || ProcessRunning.IsStartFailure(ex))
        {
            return ("", $"{candidate}: {CouldNotRun} ({ex.Message})");
        }
    }

    // The managed copy when its record names it and it runs; a copy that will not run is named in failures.
    private async Task<ClaudeInstallation?> FindManagedAsync(List<string> failures, CancellationToken token)
    {
        if (layout is null || ClaudeCodeManaged.Installed(layout) is not { } record) return null;
        var binary = ClaudeCodeManaged.Binary(layout, record.Platform);
        var configDirectory = ClaudeCodeManaged.ConfigDirectory(layout);
        var (version, failure) = await VersionAsync(binary, ClaudeCodeEnvironment.Clean(environment, configDirectory), token).ConfigureAwait(false);
        if (failure is not null)
        {
            failures.Add(failure);
            return null;
        }
        return new ClaudeInstallation(binary, version.Length > 0 ? version : record.Version, Managed: true, ConfigDirectory: configDirectory);
    }

    public async Task<ClaudeAuthStatus> AuthAsync(ClaudeInstallation installation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(installation);
        try
        {
            var done = await runner.RunAsync(new ProcessSpec(installation.Path, ["auth", "status"], installation.Environment(environment)), ProbeTimeout, token).ConfigureAwait(false);
            return ParseAuthStatus(done.Stdout, done.ExitCode);
        }
        catch (Exception ex) when (ex is TimeoutException || ProcessRunning.IsStartFailure(ex))
        {
            return new ClaudeAuthStatus(Detail: $"claude auth status failed: {ex.Message}");
        }
    }

    public async Task<ClaudeProbe> ProbeAsync(DateTimeOffset now, CancellationToken token)
    {
        var installation = await DiscoverAsync(token).ConfigureAwait(false);
        var auth = installation.Installed ? await AuthAsync(installation, token).ConfigureAwait(false) : new ClaudeAuthStatus();
        return new ClaudeProbe(installation, auth, now);
    }
}
