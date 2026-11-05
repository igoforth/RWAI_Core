using AICore.Providers;

namespace AICore.Tests;

public class ModelHostsTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private sealed class FakeHost : IModelHost
    {
        public int Launches { get; private set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<HostExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken)
        {
            Launches++;
            onReady(true);
            Started.TrySetResult();
            try
            {
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, stopToken);
            }
            catch (OperationCanceledException)
            {
                // stopped
            }
            onReady(false);
            return HostExit.Stopped;
        }
    }

    [Fact]
    public async Task A_provider_with_a_slot_runs_its_host_with_the_client_on_the_runner()
    {
        var client = new JobClient();
        var runner = new JobRunner(new Dictionary<Type, IJobBuilder>(), () => null);
        var provider = new FakeProvider(concurrency: 2);
        var host = new FakeHost();
        var slots = new Dictionary<ModelProvider, ProviderSlot> { [ModelProvider.Local] = new(provider, host) };
        var hosts = new ModelHosts(() => ModelProvider.Local, slots, runner, client);
        var readiness = new List<bool>();
        using var stop = new CancellationTokenSource();

        var run = hosts.RunAsync(ModelSize.MINI, readiness.Add, stop.Token);
        await host.Started.Task.WaitAsync(Timeout);

        Assert.Same(runner, client.Transport);
        Assert.Same(provider, runner.Provider);
        Assert.Same(provider, hosts.Active);
        Assert.True(client.IsConnected);
        Assert.Equal(2, client.MaxConcurrentJobs);

        await stop.CancelAsync();
        Assert.Equal(HostExit.Stopped, await run.WaitAsync(Timeout));
        Assert.Null(client.Transport);
        Assert.Null(runner.Provider);
        Assert.Equal([true, false], readiness);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task A_provider_without_a_slot_runs_the_fallback_or_fails()
    {
        var client = new JobClient();
        var runner = new JobRunner(new Dictionary<Type, IJobBuilder>(), () => null);
        var fallback = new FakeHost();
        var hosts = new ModelHosts(() => ModelProvider.ChatGpt, new Dictionary<ModelProvider, ProviderSlot>(), runner, client, fallback);
        using var stop = new CancellationTokenSource();

        var run = hosts.RunAsync(ModelSize.MINI, _ => { }, stop.Token);
        await fallback.Started.Task.WaitAsync(Timeout);
        Assert.Null(client.Transport);
        await stop.CancelAsync();
        Assert.Equal(HostExit.Stopped, await run.WaitAsync(Timeout));

        var bare = new ModelHosts(() => ModelProvider.ChatGpt, new Dictionary<ModelProvider, ProviderSlot>(), runner, client);
        Assert.Equal(HostExit.Failed, await bare.RunAsync(ModelSize.MINI, _ => { }, CancellationToken.None));
        await client.DisposeAsync();
    }
}
