namespace AICore.Tests;

public class RuntimeSupervisorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private sealed class FakeInstall : IRuntimeInstall
    {
        public bool Complete { get; set; }
        public bool UpdateAvailable { get; set; }
        public int UpdateChecks { get; private set; }
        public int Installs { get; private set; }
        public int Deletes { get; private set; }
        public int[] Percents { get; set; } = [50, 100];
        // When set, InstallAsync waits here (honouring the token) before finishing.
        public TaskCompletionSource? InstallGate { get; set; }
        public TaskCompletionSource InstallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsComplete(ModelSize size) => Complete;

        public Task<bool> UpdateAvailableAsync(CancellationToken token)
        {
            UpdateChecks++;
            return Task.FromResult(UpdateAvailable);
        }

        public async Task InstallAsync(ModelSize size, Action<InstallProgress> onProgress, CancellationToken token)
        {
            Installs++;
            foreach (var percent in Percents) onProgress(new InstallProgress(percent, null));
            InstallStarted.TrySetResult();
            if (InstallGate is { } gate) await gate.Task.WaitAsync(token);
            Complete = true;
            UpdateAvailable = false;
        }

        public void Delete()
        {
            Deletes++;
            Complete = false;
        }
    }

    private sealed class FakeServer : IServerProcess
    {
        private Action<bool>? _onReady;
        private TaskCompletionSource<ServerExit>? _exit;

        public int Launches { get; private set; }
        public bool Running { get; private set; }
        public List<ModelSize> Sizes { get; } = [];
        public TaskCompletionSource Started { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // When false the stop token is ignored until Exit is called, like a server that will not die.
        public bool HonoursStop { get; set; } = true;

        public async Task<ServerExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken)
        {
            Launches++;
            Sizes.Add(size);
            Running = true;
            _onReady = onReady;
            var exit = new TaskCompletionSource<ServerExit>(TaskCreationOptions.RunContinuationsAsynchronously);
            _exit = exit;
            await using var registration = stopToken.Register(() =>
            {
                if (HonoursStop) exit.TrySetResult(ServerExit.Stopped);
            });
            Started.TrySetResult();
            var result = await exit.Task;
            Running = false;
            Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return result;
        }

        public void Ready(bool ready) => _onReady?.Invoke(ready);

        public void Exit(ServerExit exit) => _exit?.TrySetResult(exit);
    }

    // Records every snapshot and lets a test wait for a state to appear.
    private sealed class Recorder
    {
        private readonly Lock _gate = new();
        private readonly List<ServerStatusSnapshot> _snapshots = [];
        private readonly List<(RuntimeState State, TaskCompletionSource Signal)> _waiters = [];

        public IReadOnlyList<RuntimeState> States
        {
            get
            {
                lock (_gate) return [.. _snapshots.Select(s => s.State)];
            }
        }

        public IReadOnlyList<ServerStatusSnapshot> Snapshots
        {
            get
            {
                lock (_gate) return [.. _snapshots];
            }
        }

        public void Record(ServerStatusSnapshot snapshot)
        {
            lock (_gate)
            {
                _snapshots.Add(snapshot);
                foreach (var (state, signal) in _waiters.Where(w => w.State == snapshot.State).ToList())
                {
                    signal.TrySetResult();
                    _waiters.Remove((state, signal));
                }
            }
        }

        // Resolves when the state is published after this call.
        public Task Next(RuntimeState state)
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) _waiters.Add((state, signal));
            return signal.Task.WaitAsync(Timeout);
        }
    }

    private static (RuntimeSupervisor Runtime, FakeInstall Install, FakeServer Server, Recorder Recorder) Build(bool installed = true)
    {
        var install = new FakeInstall { Complete = installed };
        var server = new FakeServer();
        var recorder = new Recorder();
        var runtime = new RuntimeSupervisor(install, server, status => status.ToString()) { Published = recorder.Record };
        return (runtime, install, server, recorder);
    }

    [Fact]
    public void Starts_disabled()
    {
        var (runtime, _, _, recorder) = Build();

        Assert.Equal(RuntimeState.Disabled, runtime.State);
        Assert.Equal(ServerStatus.Offline, runtime.Snapshot.Status);
        Assert.Empty(recorder.States);
    }

    [Fact]
    public async Task Refreshing_an_online_snapshot_words_it_again()
    {
        var words = "Online";
        var install = new FakeInstall { Complete = true };
        var server = new FakeServer();
        var recorder = new Recorder();
        var runtime = new RuntimeSupervisor(install, server, status => status == ServerStatus.Online ? words : status.ToString()) { Published = recorder.Record };
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.SMALL, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        words = "在线";
        runtime.RefreshSnapshot();

        Assert.Equal(RuntimeState.Online, runtime.State);
        Assert.Equal("在线", runtime.Snapshot.Text);
    }

    [Fact]
    public async Task Enable_without_a_complete_install_installs_then_starts_then_goes_online()
    {
        var (runtime, install, server, recorder) = Build(installed: false);
        var online = recorder.Next(RuntimeState.Online);

        runtime.Enable(ModelSize.SMALL, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        Assert.Equal([RuntimeState.Installing, RuntimeState.Installing, RuntimeState.Installing, RuntimeState.Starting, RuntimeState.Online], recorder.States);
        Assert.Equal(["Busy 0%", "Busy 50%", "Busy 100%", "Busy", "Online"], recorder.Snapshots.Select(s => s.Text));
        Assert.Equal([true, true, true, false, false], recorder.Snapshots.Select(s => s.ShowsProgress));
        Assert.Equal(1, install.Installs);
        Assert.Equal(0, install.UpdateChecks);
        Assert.Equal([ModelSize.SMALL], server.Sizes);
    }

    [Fact]
    public async Task Enable_with_an_update_check_checks_first_and_skips_the_install_when_current()
    {
        var (runtime, install, server, recorder) = Build();
        var starting = recorder.Next(RuntimeState.Starting);

        runtime.Enable(ModelSize.MINI, checkForUpdates: true);
        await starting;
        await server.Started.Task.WaitAsync(Timeout);

        Assert.Equal([RuntimeState.CheckingUpdate, RuntimeState.Starting], recorder.States);
        Assert.Equal(1, install.UpdateChecks);
        Assert.Equal(0, install.Installs);
        Assert.Equal(1, server.Launches);
    }

    [Fact]
    public async Task Enable_with_an_update_check_installs_when_a_newer_release_exists()
    {
        var (runtime, install, _, recorder) = Build();
        install.UpdateAvailable = true;
        var starting = recorder.Next(RuntimeState.Starting);

        runtime.Enable(ModelSize.MINI, checkForUpdates: true);
        await starting;

        Assert.Equal([RuntimeState.CheckingUpdate, RuntimeState.Installing, RuntimeState.Installing, RuntimeState.Installing, RuntimeState.Starting], recorder.States);
        Assert.Equal(1, install.Installs);
    }

    [Fact]
    public async Task Enable_is_a_no_op_while_a_run_is_in_progress()
    {
        var (runtime, _, server, recorder) = Build();
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        runtime.Enable(ModelSize.MINI, checkForUpdates: true);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await Task.Delay(50);

        Assert.Equal(1, server.Launches);
        Assert.Equal(RuntimeState.Online, runtime.State);
    }

    [Fact]
    public async Task Enable_with_another_tier_restarts_the_server_on_that_tier()
    {
        var (runtime, _, server, recorder) = Build();
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        var stopping = recorder.Next(RuntimeState.Stopping);
        var onlineAgain = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.LARGE, checkForUpdates: false);
        await stopping;
        for (var i = 0; i < 100 && server.Launches < 2; i++) await Task.Delay(10);
        server.Ready(true);
        await onlineAgain;

        Assert.Equal([ModelSize.MINI, ModelSize.LARGE], server.Sizes);
        Assert.Equal(RuntimeState.Online, runtime.State);
    }

    [Fact]
    public async Task Disable_while_online_stops_the_server_and_ends_disabled()
    {
        var (runtime, _, server, recorder) = Build();
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;
        var disabled = recorder.Next(RuntimeState.Disabled);

        runtime.Disable();
        await disabled;

        Assert.Equal([RuntimeState.Starting, RuntimeState.Online, RuntimeState.Stopping, RuntimeState.Disabled], recorder.States);
        Assert.False(server.Running);
    }

    [Fact]
    public async Task Disable_while_installing_cancels_the_install_and_ends_disabled()
    {
        var (runtime, install, server, recorder) = Build(installed: false);
        install.InstallGate = new TaskCompletionSource();
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await install.InstallStarted.Task.WaitAsync(Timeout);
        var disabled = recorder.Next(RuntimeState.Disabled);

        runtime.Disable();
        await disabled;

        Assert.Equal(RuntimeState.Stopping, recorder.States[^2]);
        Assert.False(install.Complete);
        Assert.Equal(0, server.Launches);
    }

    [Fact]
    public async Task Disable_from_faulted_and_from_disabled_ends_disabled_without_a_run()
    {
        var (runtime, _, server, recorder) = Build();
        runtime.Disable();
        Assert.Empty(recorder.States);

        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        var faulted = recorder.Next(RuntimeState.Faulted);
        server.Exit(ServerExit.Failed);
        await faulted;

        runtime.Disable();

        Assert.Equal(RuntimeState.Disabled, runtime.State);
        Assert.True(runtime.Activity.IsCompleted);
    }

    [Fact]
    public async Task A_server_exit_while_online_faults_and_enable_launches_again()
    {
        var (runtime, _, server, recorder) = Build();
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;
        var faulted = recorder.Next(RuntimeState.Faulted);

        server.Exit(ServerExit.Failed);
        await faulted;
        Assert.Equal(ServerStatus.Error, runtime.Snapshot.Status);

        var starting = recorder.Next(RuntimeState.Starting);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await starting;
        await server.Started.Task.WaitAsync(Timeout);

        Assert.Equal(2, server.Launches);
        Assert.Equal([RuntimeState.Starting, RuntimeState.Online, RuntimeState.Faulted, RuntimeState.Starting], recorder.States);
    }

    [Fact]
    public async Task Readiness_lost_while_online_goes_back_to_starting()
    {
        var (runtime, _, server, recorder) = Build();
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        server.Ready(false);
        Assert.Equal(RuntimeState.Starting, runtime.State);
        server.Ready(true);
        Assert.Equal(RuntimeState.Online, runtime.State);
    }

    [Fact]
    public async Task Readiness_reported_during_a_stop_is_ignored()
    {
        var (runtime, _, server, recorder) = Build();
        server.HonoursStop = false;
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        runtime.Disable();
        server.Ready(false);
        Assert.Equal(RuntimeState.Stopping, runtime.State);

        var disabled = recorder.Next(RuntimeState.Disabled);
        server.Exit(ServerExit.Stopped);
        await disabled;
    }

    [Fact]
    public async Task Enable_after_disable_restarts_once_the_previous_server_is_gone()
    {
        var (runtime, _, server, recorder) = Build();
        server.HonoursStop = false;
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        runtime.Disable();
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await Task.Delay(50);
        Assert.Equal(1, server.Launches);
        Assert.Equal(RuntimeState.Stopping, runtime.State);

        var starting = recorder.Next(RuntimeState.Starting);
        server.Exit(ServerExit.Stopped);
        await starting;
        await server.Started.Task.WaitAsync(Timeout);

        Assert.Equal(2, server.Launches);
        Assert.Equal([RuntimeState.Starting, RuntimeState.Online, RuntimeState.Stopping, RuntimeState.Starting], recorder.States);
    }

    [Fact]
    public async Task Reinstall_stops_the_server_before_deleting_and_installing_again()
    {
        var (runtime, install, server, recorder) = Build();
        server.HonoursStop = false;
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        runtime.Reinstall(ModelSize.MEDIUM);
        await Task.Delay(50);
        Assert.Equal(0, install.Deletes);
        Assert.Equal(RuntimeState.Stopping, runtime.State);

        var starting = recorder.Next(RuntimeState.Starting);
        server.Exit(ServerExit.Stopped);
        await starting;
        await server.Started.Task.WaitAsync(Timeout);

        Assert.Equal(1, install.Deletes);
        Assert.Equal(1, install.Installs);
        Assert.Equal([ModelSize.MINI, ModelSize.MEDIUM], server.Sizes);
        Assert.Equal([RuntimeState.Starting, RuntimeState.Online, RuntimeState.Stopping, RuntimeState.Installing, RuntimeState.Installing, RuntimeState.Installing, RuntimeState.Starting], recorder.States);
        Assert.Equal("Busy 0%", recorder.Snapshots[3].Text);
    }

    [Fact]
    public async Task An_install_that_leaves_the_runtime_incomplete_faults()
    {
        var install = new FakeInstall { Complete = false };
        var server = new FakeServer();
        var recorder = new Recorder();
        var runtime = new RuntimeSupervisor(new IncompleteInstall(install), server, status => status.ToString()) { Published = recorder.Record };
        var faulted = recorder.Next(RuntimeState.Faulted);

        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await faulted;

        Assert.Equal(0, server.Launches);
        Assert.Equal(1, install.Installs);
    }

    // An installer whose download never makes the layout complete.
    private sealed class IncompleteInstall(FakeInstall inner) : IRuntimeInstall
    {
        public bool IsComplete(ModelSize size) => false;
        public Task<bool> UpdateAvailableAsync(CancellationToken token) => inner.UpdateAvailableAsync(token);
        public Task InstallAsync(ModelSize size, Action<InstallProgress> onProgress, CancellationToken token) => inner.InstallAsync(size, onProgress, token);
        public void Delete() => inner.Delete();
    }

    [Fact]
    public async Task DisableAndWait_returns_when_the_server_is_gone_or_at_the_timeout()
    {
        var (runtime, _, server, recorder) = Build();
        server.HonoursStop = false;
        var online = recorder.Next(RuntimeState.Online);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await server.Started.Task.WaitAsync(Timeout);
        server.Ready(true);
        await online;

        Assert.False(runtime.DisableAndWait(TimeSpan.FromMilliseconds(100)));
        Assert.Equal(RuntimeState.Stopping, runtime.State);

        server.Exit(ServerExit.Stopped);
        Assert.True(runtime.DisableAndWait(Timeout));
        Assert.Equal(RuntimeState.Disabled, runtime.State);
        Assert.True(runtime.DisableAndWait(TimeSpan.Zero));
    }

    [Fact]
    public async Task IsInstalled_is_memoised_until_the_next_transition()
    {
        var (runtime, install, server, recorder) = Build(installed: false);

        Assert.False(runtime.IsInstalled(ModelSize.MINI));
        install.Complete = true;
        Assert.False(runtime.IsInstalled(ModelSize.MINI));
        Assert.True(runtime.IsInstalled(ModelSize.SMALL));

        var starting = recorder.Next(RuntimeState.Starting);
        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        await starting;
        await server.Started.Task.WaitAsync(Timeout);

        Assert.True(runtime.IsInstalled(ModelSize.MINI));
    }

    [Fact]
    public async Task Sign_in_needed_replaces_the_starting_text_and_is_dropped_when_the_run_ends()
    {
        var install = new FakeInstall { Complete = true };
        var server = new FakeServer();
        var runtime = new RuntimeSupervisor(install, server, status => status.ToString(), () => "sign in");

        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        Assert.True(SpinWait.SpinUntil(() => runtime.State == RuntimeState.Starting, 2000));
        Assert.Equal("Busy", runtime.Snapshot.Text);

        runtime.SignInNeeded(true);
        Assert.Equal(RuntimeState.Starting, runtime.State);
        Assert.Equal("sign in", runtime.Snapshot.Text);
        Assert.False(runtime.Snapshot.ShowsProgress);

        runtime.SignInNeeded(false);
        Assert.Equal("Busy", runtime.Snapshot.Text);

        runtime.SignInNeeded(true);
        runtime.Disable();
        await runtime.Activity.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(RuntimeState.Disabled, runtime.State);
        Assert.Equal("Offline", runtime.Snapshot.Text);
    }

    [Fact]
    public async Task Any_wait_on_the_player_replaces_the_starting_text()
    {
        var install = new FakeInstall { Complete = true };
        var server = new FakeServer();
        var runtime = new RuntimeSupervisor(install, server, status => status.ToString(), () => "sign in");
        static string NotInstalled() => "not installed";
        Func<string> notInstalled = NotInstalled;

        runtime.Enable(ModelSize.MINI, checkForUpdates: false);
        Assert.True(SpinWait.SpinUntil(() => runtime.State == RuntimeState.Starting, 2000));

        runtime.WaitingFor(notInstalled);
        Assert.Equal("not installed", runtime.Snapshot.Text);
        runtime.SignInNeeded(true);
        Assert.Equal("sign in", runtime.Snapshot.Text);
        runtime.WaitingFor(null);
        Assert.Equal("Busy", runtime.Snapshot.Text);

        runtime.WaitingFor(notInstalled);
        runtime.Disable();
        await runtime.Activity.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("Offline", runtime.Snapshot.Text);
    }
}
