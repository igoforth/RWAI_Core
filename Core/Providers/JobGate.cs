namespace AICore.Providers;

// Admits up to Limit jobs at once. A job the provider throttled (a 429, or a plan cap its status now reports) makes
// the gate admit one job at a time until a job succeeds, so a capped account is not hit by every queued job at once.
public sealed class JobGate(int limit)
{
    private readonly Lock gate = new();
    private readonly List<TaskCompletionSource> waiters = [];
    private int running;
    private bool serial;

    public int Limit { get; } = Math.Max(1, limit);

    public bool Serial
    {
        get
        {
            lock (gate) return serial;
        }
    }

    public int Effective => Serial ? 1 : Limit;

    public int Running
    {
        get
        {
            lock (gate) return running;
        }
    }

    // Runs work in a slot; throttled says whether a ProviderException means the provider is shedding load.
    public async Task<T> RunAsync<T>(Func<Task<T>> work, Func<ProviderException, bool> throttled, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(throttled);
        await EnterAsync(token).ConfigureAwait(false);
        try
        {
            T result;
            try
            {
                result = await work().ConfigureAwait(false);
            }
            catch (ProviderException error)
            {
                if (throttled(error))
                {
                    lock (gate) serial = true;
                }
                throw;
            }
            lock (gate)
            {
                serial = false;
                WakeLocked();
            }
            return result;
        }
        finally
        {
            Leave();
        }
    }

    // Whether a failed job says the provider is shedding load: an HTTP 429, or a plan cap its status now reports.
    public static bool IsThrottle(ProviderException error, ProviderStatus status)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(status);
        return error.HttpStatus == 429 || status.Limit == ProviderLimit.PlanCap;
    }

    private async Task EnterAsync(CancellationToken token)
    {
        while (true)
        {
            TaskCompletionSource waiter;
            lock (gate)
            {
                if (running < (serial ? 1 : Limit))
                {
                    running++;
                    return;
                }
                waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waiters.Add(waiter);
            }
            await waiter.Task.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private void Leave()
    {
        lock (gate)
        {
            running--;
            WakeLocked();
        }
    }

    private void WakeLocked()
    {
        foreach (var waiter in waiters) _ = waiter.TrySetResult();
        waiters.Clear();
    }
}
