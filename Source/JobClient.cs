using System.Collections.Concurrent;

namespace AICore;

public sealed class JobClient : IAsyncDisposable
{
    private static readonly Lazy<JobClient> _instance = new(() => new JobClient());
    private static int jobCounter;
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly ConcurrentQueue<PendingJob> _pending = new();
    private readonly ConcurrentDictionary<uint, InFlightJob> _inFlight = new();
    private CancellationTokenSource _lifetime = new();
    private IJobTransport? _transport;
    private bool _disposed;
    private bool _warnedNoTransport;

    internal JobClient() { }

    public static JobClient Instance => _instance.Value;

    public bool IsConnected => _transport?.IsConnected == true;

    // Installed by whoever owns the server connection; null until a transport exists.
    public IJobTransport? Transport
    {
        get => _transport;
        set => _transport = value;
    }

    public static void UpdateRunningState(bool enabled)
    {
        Tools.SafeAsync(() => Instance.UpdateRunningStateAsync(enabled));
    }

    public async Task UpdateRunningStateAsync(bool enabled)
    {
        await _stateLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                if (_lifetime.IsCancellationRequested)
                {
                    _lifetime.Dispose();
                    _lifetime = new CancellationTokenSource();
                }

                if (_transport == null)
                {
                    if (!_warnedNoTransport)
                    {
                        LogTool.Warning("JobClient has no transport; jobs will queue until one is installed.");
                        _warnedNoTransport = true;
                    }
                    return;
                }

                if (!_transport.IsConnected)
                    await _transport.ConnectAsync(_lifetime.Token).ConfigureAwait(false);

                FlushPending();
            }
            else
            {
                await _lifetime.CancelAsync().ConfigureAwait(false);
                if (_transport != null)
                    await _transport.DisconnectAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _ = _stateLock.Release();
        }
    }

    public void AddJob(JobRequest request, Func<JobResponse, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(callback);

        if (request.JobId == 0)
            request.JobId = (uint)Interlocked.Increment(ref jobCounter);
        request.Time = DateTime.UtcNow;
        request.Language = UpdateLanguage.activeLanguage;

        _pending.Enqueue(new PendingJob(request, callback));
        if (IsConnected) FlushPending();
    }

    // Called periodically from the game thread scheduler: delivers finished responses to their callbacks.
    public async Task MonitorJobsAsync()
    {
        foreach (var (jobId, job) in _inFlight)
        {
            if (!job.Call.IsCompleted) continue;
            if (!_inFlight.TryRemove(jobId, out _)) continue;

            try
            {
                var response = await job.Call.ConfigureAwait(false);
                await job.Callback(response).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // shutting down; the job is dropped
            }
            catch (Exception ex)
            {
                LogTool.Error($"Error processing job {jobId}: {ex.Message}");
            }
        }
    }

    private void FlushPending()
    {
        var transport = _transport;
        if (transport == null || !transport.IsConnected) return;

        while (_pending.TryDequeue(out var pending))
        {
            var call = transport.SendAsync(pending.Request, _lifetime.Token);
            _inFlight[pending.Request.JobId] = new InFlightJob(call, pending.Callback);
#if DEBUG
            LogTool.Debug($"JobClient sent job {pending.Request.JobId}");
#endif
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_transport != null)
            await _transport.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _stateLock.Dispose();
    }

    private sealed record PendingJob(JobRequest Request, Func<JobResponse, Task> Callback);

    private sealed record InFlightJob(Task<JobResponse> Call, Func<JobResponse, Task> Callback);
}
