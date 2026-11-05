using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AICore.Providers;

// The release could not be fetched or did not verify; the message says why in plain words.
public sealed class ClaudeInstallException : Exception
{
    public ClaudeInstallException(string message)
        : base(message)
    {
    }

    public ClaudeInstallException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public ClaudeInstallException()
    {
    }
}

// The manifest's platform name for this machine, as the installer scripts derive it.
public static class ClaudeCodePlatform
{
    public static string Key(string system, string machine, bool? musl = null, bool? rosetta = null)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(machine);
        var arch = machine.ToUpperInvariant() switch
        {
            "X86_64" or "AMD64" or "X64" => "x64",
            "ARM64" or "AARCH64" => "arm64",
            _ => throw new ClaudeInstallException($"Claude Code has no build for the {machine} processor"),
        };
        switch (system)
        {
            case "Windows":
                return "win32-" + arch;
            case "Darwin":
                if (string.Equals(arch, "x64", StringComparison.Ordinal) && (rosetta ?? UnderRosetta())) arch = "arm64";
                return "darwin-" + arch;
            case "Linux":
                return "linux-" + arch + ((musl ?? IsMusl()) ? "-musl" : "");
            default:
                throw new ClaudeInstallException($"Claude Code has no build for {system}");
        }
    }

    public static string Key() => Key(ClaudeCodeEnvironment.SystemName, RuntimeInformation.OSArchitecture.ToString());

    // The key, or the plain Linux x64 one on a machine without a build (only a file name hangs on it there).
    public static string KeyOrDefault()
    {
        try
        {
            return Key();
        }
        catch (ClaudeInstallException)
        {
            return "linux-x64";
        }
    }

    // The installer script's test: a musl loader in /lib, or ldd saying musl.
    public static bool IsMusl()
    {
        if (File.Exists("/lib/libc.musl-x86_64.so.1") || File.Exists("/lib/libc.musl-aarch64.so.1")) return true;
        return Run("ldd", "/bin/ls").Contains("musl", StringComparison.Ordinal);
    }

    // An x86_64 process on an Apple Silicon Mac: the native arm64 binary is the one to fetch.
    public static bool UnderRosetta() => string.Equals(Run("sysctl", "-n", "sysctl.proc_translated").Trim(), "1", StringComparison.Ordinal);

    private static string Run(string fileName, params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo(fileName) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process is null) return "";
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            return process.WaitForExit(5000) ? output : "";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return "";
        }
    }
}

public enum ClaudeInstallState
{
    Idle,
    Resolving,
    Downloading,
    Verifying,
    Done,
    Failed,
}

// What the mod polls: the state, the download's progress, the version being installed and the failure.
public sealed record ClaudeInstallStatus(ClaudeInstallState State = ClaudeInstallState.Idle, int Percent = 0, long BytesDone = 0, long TotalBytes = 0, string Version = "", string Error = "")
{
    public static string WireName(ClaudeInstallState state) => state switch
    {
        ClaudeInstallState.Idle => "idle",
        ClaudeInstallState.Resolving => "resolving",
        ClaudeInstallState.Downloading => "downloading",
        ClaudeInstallState.Verifying => "verifying",
        ClaudeInstallState.Done => "done",
        ClaudeInstallState.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public ProviderInstallStatusResult ToResult() => new(WireName(State), Percent, BytesDone, TotalBytes, Version, Error);
}

// Installing Claude Code for the player: the official native release, fetched the way Anthropic's own installer
// scripts fetch it, into a directory of our own. The scripts read a channel file (stable or latest) for the
// version, the version's manifest.json for the platform's checksum and size, download <version>/<platform>/claude
// and verify the SHA-256 before running it. This does the same (resuming a cut download from its .part), keeps the
// binary under RWAI/bin/claude/ with a record of the version it is, and never touches the file afterwards: it runs
// exactly as published, with DISABLE_AUTOUPDATER=1 and DISABLE_UPDATES=1, and an update is a fresh download of the
// channel's newest version. The manifest's detached PGP signature is not checked (the scripts do not either).
public sealed class ClaudeCodeInstaller(RuntimeLayout layout, HttpClient http, string? platformKey = null, Uri? releases = null) : IDisposable
{
    public const string DefaultReleases = "https://downloads.claude.ai/claude-code-releases";
    public static IReadOnlyList<string> Channels { get; } = ["stable", "latest"];
    public const string DefaultChannel = "stable";
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly Regex VersionPattern = new(@"^\d+\.\d+\.\d+(?:-\S+)?$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);
    private static readonly Regex ChecksumPattern = new("^[a-f0-9]{64}$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);

    private readonly string releasesBase = (releases?.AbsoluteUri ?? DefaultReleases).TrimEnd('/');
    private readonly Lock gate = new();
    private Task? run;
    private CancellationTokenSource? stop;
    private ClaudeInstallStatus status = new();

    // Told when the copy is in place, so the provider probes again.
    public Action? Installed { get; set; }

    public ClaudeInstallStatus Status
    {
        get
        {
            lock (gate) return status;
        }
        private set
        {
            lock (gate) status = value;
        }
    }

    public bool Running
    {
        get
        {
            lock (gate) return run is { IsCompleted: false };
        }
    }

    // Begins an install (or an update to the channel's newest version) in the background; false when one is running.
    public bool Start(string channel = DefaultChannel, bool update = false)
    {
        lock (gate)
        {
            if (run is { IsCompleted: false }) return false;
            status = new ClaudeInstallStatus(ClaudeInstallState.Resolving);
            stop?.Dispose();
            stop = new CancellationTokenSource();
            var token = stop.Token;
            run = Task.Run(() => RunAsync(channel, update, token), CancellationToken.None);
            return true;
        }
    }

    public Task WaitAsync()
    {
        lock (gate) return run ?? Task.CompletedTask;
    }

    public async Task CancelAsync()
    {
        Task? running;
        lock (gate)
        {
            running = run is { IsCompleted: false } ? run : null;
            if (running is not null) stop?.Cancel();
        }
        if (running is null) return;
        await running.ConfigureAwait(false);
        Status = new ClaudeInstallStatus(ClaudeInstallState.Failed, Error: "cancelled");
    }

    private async Task RunAsync(string channel, bool update, CancellationToken token)
    {
        try
        {
            var record = await InstallAsync(channel, update, token).ConfigureAwait(false);
            Status = new ClaudeInstallStatus(ClaudeInstallState.Done, 100, record.Size, record.Size, record.Version);
            Installed?.Invoke();
        }
        catch (OperationCanceledException)
        {
            Status = Status with { State = ClaudeInstallState.Failed, Error = "cancelled" };
        }
        catch (ClaudeInstallException error)
        {
            LogTool.Warning($"Claude Code install failed: {error.Message}");
            Status = Status with { State = ClaudeInstallState.Failed, Error = error.Message };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LogTool.Warning($"Claude Code install failed: {error.Message}");
            Status = Status with { State = ClaudeInstallState.Failed, Error = $"could not write the file: {error.Message}" };
        }
    }

    // Fetches the channel's version (or keeps the recorded one when it is current and no update was asked for),
    // verifies it and puts it in place; returns the record.
    public async Task<ClaudeInstallRecord> InstallAsync(string channel = DefaultChannel, bool update = false, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        var key = platformKey ?? ClaudeCodePlatform.Key();
        var version = await ResolveVersionAsync(channel, token).ConfigureAwait(false);
        var current = ClaudeCodeManaged.Installed(layout);
        if (current is not null && string.Equals(current.Platform, key, StringComparison.Ordinal) && (string.Equals(current.Version, version, StringComparison.Ordinal) || !update))
            return current;
        var (checksum, size, name) = await FetchEntryAsync(version, key, token).ConfigureAwait(false);
        Status = new ClaudeInstallStatus(ClaudeInstallState.Downloading, TotalBytes: size, Version: version);
        var directory = ClaudeCodeManaged.Directory(layout);
        _ = Directory.CreateDirectory(directory);
        var staged = Path.Combine(directory, $"{name}.{version}");
        await DownloadAsync(new Uri($"{releasesBase}/{version}/{key}/{name}"), staged, size, token).ConfigureAwait(false);
        Status = Status with { State = ClaudeInstallState.Verifying };
        var actual = await Task.Run(() => Sha256(staged), token).ConfigureAwait(false);
        if (!string.Equals(actual, checksum, StringComparison.Ordinal) || new FileInfo(staged).Length != size)
        {
            File.Delete(staged);
            throw new ClaudeInstallException($"Claude Code {version} did not verify (checksum mismatch); the download was discarded");
        }
        var binary = Path.Combine(directory, name);
        File.Move(staged, binary, overwrite: true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(binary, File.GetUnixFileMode(binary) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        var record = new ClaudeInstallRecord(
            version, key, checksum, size,
            Channels.Contains(channel, StringComparer.Ordinal) ? channel : DefaultChannel,
            DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        record.Save(ClaudeCodeManaged.RecordPath(layout));
        LogTool.Message($"Claude Code {version} ({key}) installed at {binary}");
        return record;
    }

    // The version a channel names, or the version given; anything else is refused.
    public async Task<string> ResolveVersionAsync(string target, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (VersionPattern.IsMatch(target)) return target;
        if (!Channels.Contains(target, StringComparer.Ordinal)) throw new ClaudeInstallException($"unknown Claude Code channel '{target}'");
        var (code, body) = await GetAsync(new Uri($"{releasesBase}/{target}"), $"could not reach the Claude Code releases", token).ConfigureAwait(false);
        if (code != HttpStatusCode.OK) throw new ClaudeInstallException($"the Claude Code releases answered {(int)code} for {target}");
        var version = body.Trim();
        if (!VersionPattern.IsMatch(version)) throw new ClaudeInstallException($"the Claude Code releases named no version for {target}: '{ClaudeCodeDiscovery.Clip(version, 40)}'");
        return version;
    }

    // The platform's checksum, size and binary name from the version's manifest.
    public async Task<(string Checksum, long Size, string Binary)> FetchEntryAsync(string version, string key, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(key);
        var (code, body) = await GetAsync(new Uri($"{releasesBase}/{version}/manifest.json"), $"could not fetch the manifest for {version}", token).ConfigureAwait(false);
        if (code != HttpStatusCode.OK) throw new ClaudeInstallException($"the manifest for {version} answered {(int)code}");
        JsonNode? manifest;
        try
        {
            manifest = JsonNode.Parse(body);
        }
        catch (JsonException error)
        {
            throw new ClaudeInstallException($"the manifest for {version} is not JSON", error);
        }
        if ((manifest as JsonObject)?["platforms"] is not JsonObject platforms || platforms[key] is not JsonObject entry)
            throw new ClaudeInstallException($"Claude Code {version} has no build for {key}");
        var checksum = ClaudeCodeDiscovery.Text(entry["checksum"]) ?? "";
        var size = entry["size"] is JsonValue value && value.TryGetValue<long>(out var bytes) ? bytes : 0;
        if (!ChecksumPattern.IsMatch(checksum) || size <= 0) throw new ClaudeInstallException($"the manifest's entry for {key} is incomplete");
        return (checksum, size, ClaudeCodeDiscovery.Text(entry["binary"]) is { Length: > 0 } binary ? binary : ClaudeCodeManaged.BinaryName(key));
    }

    private async Task<(HttpStatusCode Code, string Body)> GetAsync(Uri url, string unreachable, CancellationToken token)
    {
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(RequestTimeout);
            using var response = await http.GetAsync(url, bounded.Token).ConfigureAwait(false);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(bounded.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            throw new ClaudeInstallException($"{unreachable}: {ex.Message}", ex);
        }
    }

    // Streams the release to "<staged>.part", continuing from what the file already holds, then renames it to staged.
    private async Task DownloadAsync(Uri url, string staged, long total, CancellationToken token)
    {
        var part = staged + ".part";
        if (File.Exists(part) && new FileInfo(part).Length > total) File.Delete(part);
        if (File.Exists(part) && new FileInfo(part).Length == total)
        {
            File.Move(part, staged, overwrite: true);
            return;
        }
        var progress = new DownloadProgress([total], report => Status = Status with { Percent = report.Percent, BytesDone = Math.Min(total, total * report.Percent / 100), TotalBytes = total });
        try
        {
            _ = await new HttpDownloader(http).DownloadFileAsync(url, staged, resume: true, progress, 0, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !token.IsCancellationRequested))
        {
            throw new ClaudeInstallException($"the download was cut: {ex.Message}", ex);
        }
        Status = Status with { Percent = 100, BytesDone = total, TotalBytes = total };
    }

    public void Dispose()
    {
        lock (gate) stop?.Dispose();
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
