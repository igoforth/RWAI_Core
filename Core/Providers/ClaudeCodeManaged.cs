using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AICore.Providers;

// bin/claude/install.json: the release the managed copy is, as the installer recorded it.
public sealed record ClaudeInstallRecord(string Version, string Platform, string Checksum, long Size, string Channel, string InstalledAt)
{
    public const string FileName = "install.json";

    public static ClaudeInstallRecord? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject data || ClaudeCodeDiscovery.Text(data["version"]) is not { } version) return null;
            return new ClaudeInstallRecord(
                version,
                ClaudeCodeDiscovery.Text(data["platform"]) ?? "",
                ClaudeCodeDiscovery.Text(data["checksum"]) ?? "",
                data["size"] is JsonValue size && size.TryGetValue<long>(out var bytes) ? bytes : 0,
                ClaudeCodeDiscovery.Text(data["channel"]) ?? ClaudeCodeInstaller.DefaultChannel,
                ClaudeCodeDiscovery.Text(data["installed_at"]) ?? "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogTool.Warning($"Claude Code install record ignored: {ex.Message}");
            return null;
        }
    }

    public void Save(string path)
    {
        var temporary = Path.ChangeExtension(path, ".tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, ClaudeInstallJsonContext.Default.ClaudeInstallRecord));
        File.Move(temporary, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, WriteIndented = true)]
[JsonSerializable(typeof(ClaudeInstallRecord))]
internal sealed partial class ClaudeInstallJsonContext : JsonSerializerContext;

// The copy of Claude Code RimWorldAI installs for a player who has none the game can run: where it lives, how it
// is told apart from the player's own, and how it is removed. Only paths under RWAI/ are touched; the player's
// install and ~/.claude stay as they are, and nothing is read on the way.
public static class ClaudeCodeManaged
{
    public const string ProviderName = "claude_cli";
    public static readonly TimeSpan RemoveRetry = TimeSpan.FromMilliseconds(500);
    public const int RemoveAttempts = 5;

    // RWAI/bin/claude/: the managed copy and its record, beside the runtime's other binaries.
    public static string Directory(RuntimeLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Path.Combine(layout.Bin, "claude");
    }

    public static string RecordPath(RuntimeLayout layout) => Path.Combine(Directory(layout), ClaudeInstallRecord.FileName);

    public static string BinaryName(string platformKey)
    {
        ArgumentNullException.ThrowIfNull(platformKey);
        return platformKey.StartsWith("win32", StringComparison.Ordinal) ? "claude.exe" : "claude";
    }

    public static string Binary(RuntimeLayout layout, string platformKey) => Path.Combine(Directory(layout), BinaryName(platformKey));

    // RWAI/providers/claude_cli/: the requests' working directory, empty so no CLAUDE.md or project settings apply.
    public static string WorkingDirectory(RuntimeLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Path.Combine(layout.Providers, ProviderName);
    }

    // RWAI/providers/claude_cli/config: where the managed copy keeps its login and settings.
    public static string ConfigDirectory(RuntimeLayout layout) => Path.Combine(WorkingDirectory(layout), "config");

    // RWAI/providers/claude_cli/login: the sign-in's scratch (the $BROWSER helper and the page it wrote).
    public static string LoginDirectory(RuntimeLayout layout) => Path.Combine(WorkingDirectory(layout), "login");

    // The record when the managed copy is present at the size the record names.
    public static ClaudeInstallRecord? Installed(RuntimeLayout layout)
    {
        if (ClaudeInstallRecord.Load(RecordPath(layout)) is not { } record) return null;
        var binary = new FileInfo(Binary(layout, record.Platform));
        return binary.Exists && binary.Length == record.Size ? record : null;
    }

    // Uninstalls the managed copy: its own claude auth logout first (best effort, so a login the CLI keeps outside
    // its config directory, the macOS keychain, goes too), then bin/claude/, the copy's config directory and the
    // sign-in's scratch. True when the logout confirmed; not_managed when there is no such copy, in_use when a
    // file could not be removed. The caller makes sure no request or sign-in of that copy is running.
    public static async Task<bool> RemoveAsync(RuntimeLayout layout, IProcessRunner runner, IReadOnlyDictionary<string, string> environment, Func<TimeSpan, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(environment);
        var directory = Directory(layout);
        var configDirectory = ConfigDirectory(layout);
        if (!Exists(directory) && !Exists(configDirectory))
            throw new ProviderException("there is no copy of Claude Code installed by RimWorldAI", ProviderErrorCodes.NotManaged);
        var record = ClaudeInstallRecord.Load(RecordPath(layout));
        var binary = Binary(layout, record?.Platform ?? ClaudeCodePlatform.KeyOrDefault());
        var signedOut = false;
        if (File.Exists(binary))
        {
            try
            {
                var done = await runner.RunAsync(new ProcessSpec(binary, ["auth", "logout"], ClaudeCodeEnvironment.Clean(environment, configDirectory)), ClaudeCodeDiscovery.ProbeTimeout, CancellationToken.None).ConfigureAwait(false);
                signedOut = done.ExitCode == 0;
                if (!signedOut) LogTool.Message($"claude auth logout exited {done.ExitCode} before the uninstall");
            }
            catch (Exception ex) when (ex is TimeoutException || ProcessRunning.IsStartFailure(ex))
            {
                LogTool.Warning($"claude auth logout failed before the uninstall: {ex.Message}");
            }
        }
        foreach (var path in new[] { directory, configDirectory, LoginDirectory(layout) })
            await RemoveTreeAsync(path, delay ?? (wait => Task.Delay(wait))).ConfigureAwait(false);
        LogTool.Message("Claude Code installed by RimWorldAI was uninstalled");
        return signedOut;
    }

    private static bool Exists(string path) => File.Exists(path) || System.IO.Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    // Deletes the path (a link itself, never what it points to), trying again while the OS holds a file.
    private static async Task RemoveTreeAsync(string path, Func<TimeSpan, Task> delay)
    {
        for (var attempt = 1; attempt <= RemoveAttempts; attempt++)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.LinkTarget is not null || File.Exists(path))
                {
                    if (info.LinkTarget is not null && System.IO.Directory.Exists(path)) System.IO.Directory.Delete(path, recursive: false);
                    else File.Delete(path);
                }
                else if (System.IO.Directory.Exists(path))
                {
                    System.IO.Directory.Delete(path, recursive: true);
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == RemoveAttempts) throw new ProviderException($"could not remove {path}: {ex.Message}", ex, ProviderErrorCodes.InUse);
                await delay(RemoveRetry).ConfigureAwait(false);
            }
        }
    }
}
