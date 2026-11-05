using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AICore.Providers;

// One child to run: the program, its arguments, the whole environment it gets (nothing is inherited), its working
// directory, and its standard input: Stdin is written and closed when given, the pipe is held open and never written
// when HoldStdin is set, else it is closed at once.
public sealed record ProcessSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    string WorkingDirectory = "",
    string? Stdin = null,
    bool HoldStdin = false);

public sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

// A child that was started: what it has printed so far, its exit, and the two ways to end it.
public interface IChildProcess : IDisposable
{
    int Id { get; }

    // Completes with the exit code once the child has exited and its output is drained.
    Task<int> Exited { get; }

    string Stdout { get; }

    string Stderr { get; }

    // Asks the child to stop: SIGTERM, which lets it finish what it holds (a token refresh above all).
    void AskToStop();

    void Kill();
}

// Starts children; the real one runs System.Diagnostics.Process, the tests script the answers.
public interface IProcessRunner
{
    // Throws Win32Exception when the program cannot be started.
    IChildProcess Start(ProcessSpec spec);
}

public static class ProcessRunning
{
    public static readonly TimeSpan DefaultGrace = TimeSpan.FromSeconds(5);

    // Runs the child to its end within the timeout. A timeout or a cancel asks it to stop, waits the grace, then
    // kills it (never interrupted), and surfaces as TimeoutException or OperationCanceledException.
    public static async Task<ProcessResult> RunAsync(this IProcessRunner runner, ProcessSpec spec, TimeSpan timeout, TimeSpan grace, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(spec);
        using var child = runner.Start(spec);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
        bounded.CancelAfter(timeout);
        int code;
        try
        {
            code = await child.Exited.WaitAsync(bounded.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await EndAsync(child, grace).ConfigureAwait(false);
            if (token.IsCancellationRequested) throw;
            throw new TimeoutException($"{Path.GetFileName(spec.FileName)} did not answer within {timeout.TotalSeconds:0}s");
        }
        return new ProcessResult(code, child.Stdout, child.Stderr);
    }

    public static Task<ProcessResult> RunAsync(this IProcessRunner runner, ProcessSpec spec, TimeSpan timeout, CancellationToken token) =>
        runner.RunAsync(spec, timeout, DefaultGrace, token);

    // Asks the child to stop, gives it the grace, then kills it.
    public static async Task EndAsync(IChildProcess child, TimeSpan grace)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.Exited.IsCompleted) return;
        child.AskToStop();
        try
        {
            _ = await child.Exited.WaitAsync(grace).ConfigureAwait(false);
            return;
        }
        catch (TimeoutException)
        {
            // still running
        }
        child.Kill();
        try
        {
            _ = await child.Exited.ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // gone before the kill
        }
    }

    // Whether an exception says the program could not be started or run at all.
    public static bool IsStartFailure(Exception exception) =>
        exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or PlatformNotSupportedException;
}

// Children over System.Diagnostics.Process: the environment is the spec's alone, output is gathered line by line
// in UTF-8, no window is opened.
public sealed class ProcessRunner : IProcessRunner
{
    public IChildProcess Start(ProcessSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var info = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (var argument in spec.Arguments) info.ArgumentList.Add(argument);
        if (spec.WorkingDirectory.Length > 0) info.WorkingDirectory = spec.WorkingDirectory;
        info.Environment.Clear();
        foreach (var (key, value) in spec.Environment) info.Environment[key] = value;
        var process = new Process { StartInfo = info };
        return new Child(process, spec);
    }

    private sealed class Child : IChildProcess
    {
        private readonly Process process;
        private readonly StringBuilder stdout = new();
        private readonly StringBuilder stderr = new();
        private readonly Lock gate = new();

        public Child(Process process, ProcessSpec spec)
        {
            this.process = process;
            process.OutputDataReceived += (_, args) => Append(stdout, args.Data);
            process.ErrorDataReceived += (_, args) => Append(stderr, args.Data);
            if (!process.Start()) throw new InvalidOperationException($"{spec.FileName} did not start");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Exited = WaitAsync();
            FeedStdin(spec);
        }

        public int Id => process.Id;

        public Task<int> Exited { get; }

        public string Stdout
        {
            get
            {
                lock (gate) return stdout.ToString();
            }
        }

        public string Stderr
        {
            get
            {
                lock (gate) return stderr.ToString();
            }
        }

        private void Append(StringBuilder target, string? line)
        {
            if (line is null) return;
            lock (gate) target.Append(line).Append('\n');
        }

        private async Task<int> WaitAsync()
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }

        private void FeedStdin(ProcessSpec spec)
        {
            if (spec.HoldStdin) return;
            if (spec.Stdin is null)
            {
                process.StandardInput.Close();
                return;
            }
            var text = spec.Stdin;
            _ = Task.Run(async () =>
            {
                try
                {
                    await process.StandardInput.WriteAsync(text).ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // the child closed its input first
                }
                catch (ObjectDisposedException)
                {
                    // the child was disposed before the write
                }
            });
        }

        public void AskToStop()
        {
            try
            {
                if (process.HasExited) return;
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) _ = UnixProcessHelper.SendSigTERM(process);
                else process.Kill();
            }
            catch (InvalidOperationException)
            {
                // already gone
            }
        }

        public void Kill()
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // already gone
            }
            catch (Win32Exception)
            {
                // exiting as we asked
            }
        }

        public void Dispose() => process.Dispose();
    }
}
