using AICore.Diagnostics;

namespace AICore;

// What the chip's icon shows. The order indexes StatusChip's textures.
public enum ServerStatus
{
    Online,
    Busy,
    Error,
    Offline,
}

// Where the runtime is in its lifecycle. Every state but Online and the two resting states is transient.
public enum RuntimeState
{
    Disabled,
    CheckingUpdate,
    Installing,
    Starting,
    Online,
    Stopping,
    Faulted,
}

// What the UI shows: the state, the icon it maps to, its translated text, whether that text carries a download
// percentage (the chip is wider then), and while Installing the download's total in bytes once every file's
// server has reported its size (the status bar adds it after the text; the chip keeps the short form).
// Published as one object so a reader never sees a torn pair. Text is produced on first read: the first
// snapshot exists before the game has an active language.
public sealed record ServerStatusSnapshot(RuntimeState State, ServerStatus Status, Func<string> TextFactory, bool ShowsProgress, long? TotalBytes = null)
{
    private string? text;

    public string Text => text ??= TextFactory();

    public static ServerStatus StatusOf(RuntimeState state) => state switch
    {
        RuntimeState.Online => ServerStatus.Online,
        RuntimeState.Faulted => ServerStatus.Error,
        RuntimeState.Disabled => ServerStatus.Offline,
        _ => ServerStatus.Busy,
    };

    // signInText, when given, replaces the Starting text: the server is up but its provider waits for the player's sign-in.
    public static ServerStatusSnapshot From(RuntimeState state, int percent, Func<ServerStatus, string> statusText, Func<string>? signInText = null, long? totalBytes = null)
    {
        ArgumentNullException.ThrowIfNull(statusText);
        var status = StatusOf(state);
        var showsProgress = state == RuntimeState.Installing;
        if (signInText is not null && state == RuntimeState.Starting)
            return new ServerStatusSnapshot(state, status, signInText, false);
        return new ServerStatusSnapshot(state, status, () => showsProgress ? $"{statusText(status)} {percent}%" : statusText(status), showsProgress, showsProgress ? totalBytes : null);
    }
}

// The runtime files on disk: whether they are complete for a tier, whether GitHub has a newer server,
// and how to (re)download them.
public interface IRuntimeInstall
{
    bool IsComplete(ModelSize size);
    Task<bool> UpdateAvailableAsync(CancellationToken token);
    Task InstallAsync(ModelSize size, Action<InstallProgress> onProgress, CancellationToken token);
    void Delete();
}

public enum ServerExit
{
    // The stop token was honoured and the process is gone.
    Stopped,
    // The process could not start, crashed, exited on its own or lost its connection; nothing is running.
    Failed,
}

// One server process from launch to exit. RunAsync returns only once the process is gone and the job
// client's transport removed; onReady reports llamafile readiness as the server's hello and heartbeat see it.
public interface IServerProcess
{
    Task<ServerExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken);
}

// The one owner of the runtime lifecycle. Three commands (Enable, Disable, Reinstall) drive a run through
// CheckingUpdate -> Installing -> Starting -> Online; a run ends Disabled when it was asked to stop and
// Faulted when a worker failed. Runs are chained, so a launch never overlaps the previous server's stop.
public sealed class RuntimeSupervisor(IRuntimeInstall install, IServerProcess server, Func<ServerStatus, string> statusText, Func<string>? signInText = null)
{
    private readonly Lock _gate = new();
    private Run? _run;
    private ServerStatusSnapshot _snapshot = ServerStatusSnapshot.From(RuntimeState.Disabled, 0, statusText);
    private (ModelSize Size, bool Complete)? _installed;
    private Func<string>? _waiting;

    public ServerStatusSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public RuntimeState State => Snapshot.State;

    // Called inside the transition, so observers see every snapshot in order.
    public Action<ServerStatusSnapshot>? Published { get; set; }

    // The current run, for callers that need to wait for it (tests, the quit path).
    public Task Activity
    {
        get
        {
            lock (_gate) return _run?.Task ?? Task.CompletedTask;
        }
    }

    // The running server's provider waits for the player to sign in (or stopped waiting): while Starting, the
    // snapshot says so instead of "busy". The flag is dropped when a run ends.
    public void SignInNeeded(bool needed) => WaitingFor(needed ? signInText : null);

    // The running server's provider waits for the player to do something it names (install a program, sign in),
    // or null when it stopped waiting: while Starting, the snapshot carries the text instead of "busy". Dropped
    // when a run ends.
    public void WaitingFor(Func<string>? text)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_waiting, text)) return;
            _waiting = text;
            if (_snapshot.State == RuntimeState.Starting) Publish(RuntimeState.Starting);
        }
    }

    // Drops the memoised disk check, for a settings change (the provider) that alters what "installed" means.
    public void ForgetInstalled()
    {
        lock (_gate) _installed = null;
    }

    // Publishes the current state again, for a change that alters its words (the provider, the game's language): the
    // snapshot's text is made once, so readers need a fresh one. An install keeps its snapshot, whose percentage only
    // the download knows, and words its next one anew.
    public void RefreshSnapshot()
    {
        lock (_gate)
        {
            if (_snapshot.State is not RuntimeState.Installing) Publish(_snapshot.State);
        }
    }

    // Answered from the disk check memoised until the next transition, since the settings page asks every frame.
    public bool IsInstalled(ModelSize size)
    {
        lock (_gate)
        {
            if (_installed is { } known && known.Size == size) return known.Complete;
            var complete = install.IsComplete(size);
            _installed = (size, complete);
            return complete;
        }
    }

    // Starts a run unless one is already running or queued. With checkForUpdates a complete install is
    // compared against the latest release first; an incomplete one is installed either way.
    public void Enable(ModelSize size, bool checkForUpdates)
    {
        lock (_gate)
        {
            if (_run is { Finished: false } run && !run.Stop.IsCancellationRequested)
            {
                if (run.Size == size) return;
                DisableLocked(); // a different tier: the new run starts once this one is down
            }
            Queue(new Run(size, checkForUpdates, reinstall: false));
        }
    }

    // Asks the current run to stop. Nothing waits: the run publishes Disabled once its workers are done.
    public void Disable()
    {
        lock (_gate) DisableLocked();
    }

    // Stops whatever is running, deletes the runtime directory and installs again from scratch.
    public void Reinstall(ModelSize size)
    {
        lock (_gate)
        {
            DisableLocked();
            Queue(new Run(size, checkForUpdates: false, reinstall: true));
        }
    }

    // For the game's quit path, which gives the stop no time to run otherwise. Blocks the caller until the
    // run has finished or the timeout passes; returns false in the latter case.
    public bool DisableAndWait(TimeSpan timeout)
    {
        Task task;
        lock (_gate)
        {
            DisableLocked();
            task = _run?.Task ?? Task.CompletedTask;
        }
        if (task.IsCompleted) return true;
        if (task.Wait(timeout, CancellationToken.None)) return true;
        LogTool.Warning($"AI Server was still shutting down after {timeout.TotalSeconds:0}s; it exits on its own once the game is gone.");
        return false;
    }

    private void DisableLocked()
    {
        if (_run is { Finished: false } run)
        {
            // Stopping goes out before the cancel, whose callbacks can finish the run on this very thread.
            if (run.Started && _snapshot.State is not (RuntimeState.Disabled or RuntimeState.Stopping))
                Publish(RuntimeState.Stopping);
            run.Stop.Cancel();
            return;
        }
        if (_snapshot.State != RuntimeState.Disabled) Publish(RuntimeState.Disabled);
    }

    private void Queue(Run run)
    {
        var previous = _run?.Task ?? Task.CompletedTask;
        _run = run;
        run.Task = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            await ExecuteAsync(run).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    private async Task ExecuteAsync(Run run)
    {
        var token = run.Stop.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            lock (_gate) run.Started = true;

            if (run.Reinstall) install.Delete();

            var complete = install.IsComplete(run.Size);
            if (complete && run.CheckForUpdates)
            {
                Publish(RuntimeState.CheckingUpdate);
                complete = !await install.UpdateAvailableAsync(token).ConfigureAwait(false);
            }

            if (!complete)
            {
                Publish(RuntimeState.Installing, 0);
                await install.InstallAsync(run.Size, progress =>
                {
                    // a download that reports after the stop request must not pull the state back from Stopping
                    if (!token.IsCancellationRequested) Publish(RuntimeState.Installing, progress.Percent, progress.TotalBytes);
                }, token).ConfigureAwait(false);
                // A download that finished but left something missing must not launch a server.
                if (!install.IsComplete(run.Size))
                    throw new InvalidOperationException("the runtime install is still incomplete after downloading");
            }

            Publish(RuntimeState.Starting);
            var exit = await server.RunAsync(run.Size, ready => ServerReady(run, ready), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (exit == ServerExit.Failed) LogTool.Warning("AI Server stopped on its own; press Start to launch it again.");
            Finish(run, exit == ServerExit.Stopped ? RuntimeState.Disabled : RuntimeState.Faulted);
        }
        catch (OperationCanceledException)
        {
            Finish(run, RuntimeState.Disabled);
        }
        catch (Exception ex)
        {
            LogTool.Error($"RWAI runtime failed: {ex}");
            Finish(run, RuntimeState.Faulted);
        }
    }

    // Readiness is only meaningful while this run's server is up: a stop disconnects the transport,
    // which reports not-ready, and that must not pull the state back from Stopping.
    private void ServerReady(Run run, bool ready)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_run, run) || run.Finished || run.Stop.IsCancellationRequested) return;
            if (_snapshot.State is RuntimeState.Starting or RuntimeState.Online)
                Publish(ready ? RuntimeState.Online : RuntimeState.Starting);
        }
    }

    // A run that was superseded leaves the state to its successor, which publishes as soon as it starts.
    private void Finish(Run run, RuntimeState state)
    {
        lock (_gate)
        {
            run.Finished = true;
            if (ReferenceEquals(_run, run)) Publish(state);
            run.Dispose();
        }
    }

    private void Publish(RuntimeState state, int percent = 0, long? totalBytes = null)
    {
        lock (_gate)
        {
            _installed = null;
            if (_snapshot.State != state) DevLog.Runtime.Info($"{_snapshot.State} -> {state}");
            if (state is not (RuntimeState.Starting or RuntimeState.Online)) _waiting = null;
            var snapshot = ServerStatusSnapshot.From(state, percent, statusText, _waiting, totalBytes);
            Volatile.Write(ref _snapshot, snapshot);
            Published?.Invoke(snapshot);
        }
    }

    private sealed class Run(ModelSize size, bool checkForUpdates, bool reinstall) : IDisposable
    {
        public ModelSize Size { get; } = size;
        public bool CheckForUpdates { get; } = checkForUpdates;
        public bool Reinstall { get; } = reinstall;
        public CancellationTokenSource Stop { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;
        public bool Started { get; set; }
        public bool Finished { get; set; }

        public void Dispose() => Stop.Dispose();
    }
}
