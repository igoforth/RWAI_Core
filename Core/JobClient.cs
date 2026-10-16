using System.Threading.Channels;
using AICore.Diagnostics;

namespace AICore;

// Queues jobs until a transport is connected, then a single delivery loop sends them in order and hands
// each response to its callback as soon as it arrives. The server runs one job at a time, so sending
// sequentially costs nothing and keeps the ordering and the failure handling simple.
public sealed class JobClient : IAsyncDisposable
{
    // Past this many queued jobs new ones are refused, so an Online-but-transportless session cannot grow
    // the queue for as long as the player inspects art.
    public const int MaxPending = 256;
    private static readonly Lazy<JobClient> _instance = new(() => new JobClient());
    private static int jobCounter;
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly Channel<PendingJob> _queue = Channel.CreateBounded<PendingJob>(new BoundedChannelOptions(MaxPending)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private CancellationTokenSource _lifetime = new();
    private Task _delivery = Task.CompletedTask;
    private IJobTransport? _transport;
    private bool _disposed;
    private bool _warnedNoTransport;
    private readonly Lock _cancelGate = new();
    private readonly HashSet<uint> _cancelled = [];
    private CancellationTokenSource? _inFlight;
    private uint _inFlightId;

    internal JobClient() { }

    public static JobClient Instance => _instance.Value;

    // What is queued, in flight and recently finished, for the Server jobs tab.
    public JobMonitor Monitor { get; } = new();

    public bool IsConnected => _transport?.IsConnected == true;

    // Installed by whoever owns the server connection; null until a transport exists.
    public IJobTransport? Transport
    {
        get => _transport;
        set => _transport = value;
    }

    // Completes when the current delivery loop has stopped; tests and the stop path await it.
    public Task Delivery => _delivery;

    public async Task UpdateRunningStateAsync(bool enabled)
    {
        // Cancel before taking the lock: a connect in progress holds the lock while it retries,
        // and the cancellation is what makes it let go.
        if (!enabled) await _lifetime.CancelAsync().ConfigureAwait(false);

        await _stateLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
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

                if (_delivery.IsCompleted)
                {
                    var transport = _transport;
                    var token = _lifetime.Token;
                    _delivery = Task.Run(() => DeliverAsync(transport, token), CancellationToken.None);
                }
            }
            else
            {
                await _delivery.ConfigureAwait(false);
                if (_transport != null)
                    await _transport.DisconnectAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _ = _stateLock.Release();
        }
    }

    // Returns false when the job was refused because the backlog is full; it will not be delivered.
    public bool AddJob(Job job, Func<JobResponse, Task> callback) => Enqueue(job, callback, null) is not null;

    // The typed form for a caller that waits on each answer in turn: the job's id (to cancel it), or null when the
    // backlog refused it, and unanswered runs instead of the callback when the job is dropped without an answer
    // (cancelled, or failed on a live connection). A job whose connection drops stays queued for the next one.
    public uint? Submit<TResult>(Job job, Func<TResult, Task> callback, Action<JobOutcome, string> unanswered) where TResult : JobResult
    {
        ArgumentNullException.ThrowIfNull(callback);
        ArgumentNullException.ThrowIfNull(unanswered);
        return Enqueue(job, Typed(callback), unanswered);
    }

    private uint? Enqueue(Job job, Func<JobResponse, Task> callback, Action<JobOutcome, string>? unanswered)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(callback);

        var request = new JobRequest((uint)Interlocked.Increment(ref jobCounter), DateTime.UtcNow, UpdateLanguage.ActiveLanguage, job);
        if (_queue.Writer.TryWrite(new PendingJob(request, callback, unanswered)))
        {
            Monitor.Enqueued(request);
            return request.JobId;
        }
        LogTool.Warning($"JobClient backlog is full ({MaxPending}); dropping job {request.JobId}.");
        return null;
    }

    // Cancels one job: a queued job is dropped when its turn comes, the job in flight is cancelled on the
    // server through $/cancelRequest. Its callback is never run.
    public void Cancel(uint jobId)
    {
        lock (_cancelGate)
        {
            if (_inFlightId == jobId) _inFlight?.Cancel();
            else _ = _cancelled.Add(jobId);
        }
    }

    private bool TakeCancelled(uint jobId)
    {
        lock (_cancelGate) return _cancelled.Remove(jobId);
    }

    private CancellationToken BeginFlight(uint jobId, CancellationToken lifetime)
    {
        lock (_cancelGate)
        {
            _inFlight = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            _inFlightId = jobId;
            return _inFlight.Token;
        }
    }

    private void EndFlight()
    {
        lock (_cancelGate)
        {
            _inFlight?.Dispose();
            _inFlight = null;
            _inFlightId = 0;
        }
    }

    // The typed form: the callback receives the result case that matches the job kind.
    public bool AddJob<TResult>(Job job, Func<TResult, Task> callback) where TResult : JobResult
    {
        ArgumentNullException.ThrowIfNull(callback);
        return AddJob(job, Typed(callback));
    }

    private static Func<JobResponse, Task> Typed<TResult>(Func<TResult, Task> callback) where TResult : JobResult =>
        response => response.Result is TResult result
            ? callback(result)
            : throw new InvalidOperationException($"job {response.JobId} answered with {response.Result.GetType().Name}, not {typeof(TResult).Name}");

    // Runs for the life of one connection. A send that fails while the transport is still connected
    // drops that job and carries on; a lost connection ends the loop and leaves the rest queued for
    // the next one.
    private async Task DeliverAsync(IJobTransport transport, CancellationToken token)
    {
        try
        {
            while (await _queue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                if (!_queue.Reader.TryPeek(out var job)) continue;
                if (!transport.IsConnected) return;
                var jobId = job.Request.JobId;
                if (TakeCancelled(jobId))
                {
                    _ = _queue.Reader.TryRead(out _);
                    Monitor.Finished(jobId, JobOutcome.Cancelled, "cancelled before it was sent");
                    Unanswered(job, JobOutcome.Cancelled, "cancelled before it was sent");
                    continue;
                }

                JobResponse response;
                var flight = BeginFlight(jobId, token);
                try
                {
                    LogTool.Debug($"JobClient sending job {jobId}");
                    Monitor.Sent(jobId);
                    response = await transport.SendAsync(job.Request, flight).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    _ = _queue.Reader.TryRead(out _);
                    Monitor.Finished(jobId, JobOutcome.Cancelled, "cancelled on the server");
                    Unanswered(job, JobOutcome.Cancelled, "cancelled on the server");
                    continue;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogTool.Error($"Error sending job {jobId}: {ex.Message}");
                    Monitor.Finished(jobId, JobOutcome.Failed, JobSummary.Clip(ex.Message));
                    if (!transport.IsConnected) return;
                    _ = _queue.Reader.TryRead(out _);
                    Unanswered(job, JobOutcome.Failed, ex.Message);
                    continue;
                }
                finally
                {
                    EndFlight();
                }
                _ = _queue.Reader.TryRead(out _);
                Monitor.Finished(jobId, JobOutcome.Ok, JobSummary.Result(response.Result));

                using var span = DevLog.Rpc.Method($"callback {job.Request.JobId}");
                try
                {
                    await job.Callback(response).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _ = span.Fail(ex);
                    LogTool.Error($"Error processing job {job.Request.JobId}: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // disabled; whatever is still queued waits for the next connection
        }
        finally
        {
            EndFlight();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _delivery.ConfigureAwait(false);
        if (_transport != null)
            await _transport.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _stateLock.Dispose();
        EndFlight();
    }

    private static void Unanswered(PendingJob job, JobOutcome outcome, string reason)
    {
        if (job.Unanswered is not { } unanswered) return;
        try
        {
            unanswered(outcome, reason);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogTool.Error($"Error processing unanswered job {job.Request.JobId}: {ex.Message}");
        }
    }

    private sealed record PendingJob(JobRequest Request, Func<JobResponse, Task> Callback, Action<JobOutcome, string>? Unanswered);
}
