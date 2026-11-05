namespace AICore.Providers;

public enum HostExit
{
    // The stop token was honoured and the host is down.
    Stopped,
    // The host could not start, crashed or stopped on its own; nothing is running.
    Failed,
}

// What answers while the runtime is enabled: for the local model the llamafile process, for a hosted provider its
// readiness (signed in and allowed, or the player's server checked). RunAsync returns only once the host is down;
// onReady reports readiness as it changes.
public interface IModelHost
{
    Task<HostExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken);
}

// A hosted provider as a host: start runs its first check or sign-in probe, readiness follows its status, and the
// run lasts until the stop is asked for. observe, when given, sees every status the run reports.
public sealed class ProviderHost(IProvider provider, Func<CancellationToken, Task> start, Action<ProviderStatus>? observe = null) : IModelHost
{
    public async Task<HostExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken)
    {
        ArgumentNullException.ThrowIfNull(onReady);
        provider.StatusChanged = status =>
        {
            observe?.Invoke(status);
            onReady(status.Ready);
        };
        try
        {
            await start(stopToken).ConfigureAwait(false);
            observe?.Invoke(provider.Status);
            onReady(provider.Status.Ready);
            await Task.Delay(Timeout.InfiniteTimeSpan, stopToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            // stopped
        }
        catch (ProviderException error)
        {
            LogTool.Warning($"{provider.Name} could not start: {error.Message}");
            return HostExit.Failed;
        }
        finally
        {
            provider.StatusChanged = null;
            onReady(false);
        }
        return HostExit.Stopped;
    }
}

// A provider the runtime can run: who answers, and what runs while it does.
public sealed record ProviderSlot(IProvider Provider, IModelHost Host);

// The host the chosen provider needs, with the job client on the runner for the run's length. A provider with no
// slot runs the fallback host, which installs its own transport.
public sealed class ModelHosts(Func<ModelProvider> chooseProvider, IReadOnlyDictionary<ModelProvider, ProviderSlot> slots, JobRunner runner, JobClient client, IModelHost? fallback = null) : IModelHost
{
    // The provider of the run in progress, or null between runs.
    public IProvider? Active => runner.Provider;

    public async Task<HostExit> RunAsync(ModelSize size, Action<bool> onReady, CancellationToken stopToken)
    {
        var provider = chooseProvider();
        if (!slots.TryGetValue(provider, out var slot))
        {
            if (fallback is null)
            {
                LogTool.Error($"Nothing can answer for {provider}.");
                return HostExit.Failed;
            }
            return await fallback.RunAsync(size, onReady, stopToken).ConfigureAwait(false);
        }

        runner.Provider = slot.Provider;
        client.Transport = runner;
        try
        {
            await client.UpdateRunningStateAsync(true).ConfigureAwait(false);
            return await slot.Host.RunAsync(size, onReady, stopToken).ConfigureAwait(false);
        }
        finally
        {
            if (ReferenceEquals(client.Transport, runner))
            {
                await client.UpdateRunningStateAsync(false).ConfigureAwait(false);
                client.Transport = null;
            }
            runner.Provider = null;
        }
    }
}
