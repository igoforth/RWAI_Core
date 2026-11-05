using System.Text;
using System.Text.RegularExpressions;

namespace AICore.Providers;

// Claude Code's own sign-in, run as a hidden child so the player only ever sees the browser. claude auth login is
// Anthropic's flow end to end: the CLI starts a loopback listener, opens the authorization page through the program
// $BROWSER names, and finishes when the browser comes back to localhost:<port>/callback; it then stores the login
// where its config directory says and exits 0. Run with stdout not a terminal it also prints a second, paste-the-code
// URL for a machine with no browser. This points $BROWSER at a two-line helper that writes the URL it is handed to a
// file and exits, reads that URL back and hands it to the mod, which opens the browser itself. The loopback callback
// lands on the CLI's listener; nothing of ours sees the code or the token, and nothing here reads the credential.
// When the helper is not called within UrlWait (a CLI that opened the browser on its own), the sign-in goes on with
// no URL for the mod to open.
public sealed class ClaudeCodeLogin(IProcessRunner runner, string executable, IReadOnlyDictionary<string, string> environment, string directory) : IDisposable
{
    public const string UrlFile = "url.txt";
    public static readonly TimeSpan DefaultUrlWait = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(600);
    public static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(3);
    public const int TimedOutExitCode = 124;
    private const int OutputLimit = 4000;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    // the fallback line the CLI prints when stdout is not a terminal
    private static readonly Regex PrintedUrlPattern = new(@"https://\S+", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, RegexTimeout);

    private IChildProcess? child;

    public TimeSpan UrlWait { get; init; } = DefaultUrlWait;

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    // The authorization page the helper was handed; empty when the CLI opened the browser itself.
    public string Page { get; private set; } = "";

    public bool Running => child is { Exited.IsCompleted: false };

    // The program $BROWSER names: it writes its first argument to url.txt beside it and exits.
    public static string WriteHelper(string directory, bool? windows = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _ = Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, UrlFile);
        if (windows ?? OperatingSystem.IsWindows())
        {
            var helper = Path.Combine(directory, "open-url.cmd");
            // delayed expansion keeps the URL's & and % literal
            File.WriteAllText(helper, "@echo off\r\nsetlocal EnableDelayedExpansion\r\n" + $"set \"u=%~1\"\r\n>\"{target}\" echo(!u!\r\n", new UTF8Encoding(false));
            return helper;
        }
        var script = Path.Combine(directory, "open-url");
        var quoted = "'" + target.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        File.WriteAllText(script, "#!/bin/sh\nprintf '%s\\n' \"$1\" > " + quoted + "\n", new UTF8Encoding(false));
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    // Spawns claude auth login --claudeai and returns the authorization URL once the helper wrote it, or empty
    // when it did not within UrlWait. Throws when the program cannot be started.
    public async Task<string> StartAsync(CancellationToken token)
    {
        var helper = WriteHelper(directory);
        var urlFile = Path.Combine(directory, UrlFile);
        if (File.Exists(urlFile)) File.Delete(urlFile);
        var env = new Dictionary<string, string>(environment, StringComparer.Ordinal) { ["BROWSER"] = helper };
        // stdin kept open and never written: the CLI's paste prompt waits instead of reading an end of file
        child = runner.Start(new ProcessSpec(executable, ["auth", "login", "--claudeai"], env, directory, HoldStdin: true));
        var deadline = DateTime.UtcNow + UrlWait;
        while (DateTime.UtcNow < deadline && !child.Exited.IsCompleted)
        {
            if (File.Exists(urlFile))
            {
                var text = (await File.ReadAllTextAsync(urlFile, token).ConfigureAwait(false)).Trim();
                if (text.StartsWith("https://", StringComparison.Ordinal))
                {
                    Page = text;
                    break;
                }
            }
            await Task.Delay(PollInterval, token).ConfigureAwait(false);
        }
        if (Page.Length == 0 && !child.Exited.IsCompleted) LogTool.Warning("Claude Code's sign-in did not hand over its page; it may have opened the browser itself");
        return Page;
    }

    // The child's exit code; a child past Timeout is ended and reported as TimedOutExitCode.
    public async Task<int> WaitAsync()
    {
        if (child is null) throw new InvalidOperationException("StartAsync spawns the child");
        try
        {
            return await child.Exited.WaitAsync(Timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await CancelAsync().ConfigureAwait(false);
            return TimedOutExitCode;
        }
    }

    public async Task CancelAsync()
    {
        if (child is null) return;
        await ProcessRunning.EndAsync(child, CancelGrace).ConfigureAwait(false);
    }

    // The last lines the CLI printed, without the URLs, for the failure's details.
    public string Failure()
    {
        if (child is null) return "";
        var output = child.Stdout + child.Stderr;
        if (output.Length > OutputLimit) output = output[^OutputLimit..];
        var lines = output.Split('\n').Select(line => PrintedUrlPattern.Replace(line, "<url>").Trim()).Where(line => line.Length > 0).ToList();
        var tail = string.Join(" ", lines.Skip(Math.Max(0, lines.Count - 4)));
        return tail.Length > 400 ? tail[..400] : tail;
    }

    public void Dispose() => child?.Dispose();
}
