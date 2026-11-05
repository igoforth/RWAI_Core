using System.Threading.Channels;
using AICore.Diagnostics;

namespace AICore;

// Queues jobs until a transport is connected, then one delivery loop per connection keeps up to the server's
// MaxConcurrentJobs in flight, in queue order, and hands each response to its callback as soon as it arrives.
// Responses can come back in any order, so nothing here or in a caller may assume one job's callback runs before
// another's; a caller that needs an order (one pawn's profile chain) submits the next job from the previous one's
// callback. A connection that drops puts every job it had in flight back at the front of the queue, in their
// original order, for the next connection.
public sealed class JobClient : IAsyncDisposable
{
    // Past this many queued and in-flight jobs new ones are refused, so an Online-but-transportless session cannot
    // grow the queue for as long as the player inspects art.
    public const int MaxPending = 256;
    private static readonly Lazy<JobClient> _instance = new(() => new JobClient());
    private static int jobCounter;
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    // released whenever a job is queued or a flight lands, so the delivery loop looks again
    private readonly SemaphoreSlim _signal = new(0);
    private CancellationTokenSource _lifetime = new();
    private Task _delivery = Task.CompletedTask;
    private IJobTransport? _transport;
    private bool _disposed;
    private bool _warnedNoTransport;
    // guards the queue (ordered by job id), the flights and the cancelled set
    private readonly Lock _gate = new();
    private readonly LinkedList<PendingJob> _queue = [];
    private readonly Dictionary<uint, CancellationTokenSource> _flights = [];
    private readonly HashSet<uint> _cancelled = [];

    internal JobClient() { }

    public static JobClient Instance => _instance.Value;

    // What is queued, in flight and recently finished, for the Server jobs tab.
    public JobMonitor Monitor { get; } = new();

    public bool IsConnected => _transport?.IsConnected == true;

    // How many jobs the connected server answers at once; 1 with no transport or before its handshake.
    public int MaxConcurrentJobs => Math.Max(1, _transport?.MaxConcurrentJobs ?? 1);

    // Installed by whoever owns the server connection; null until a transport exists.
    public IJobTransport? Transport
    {
        get => _transport;
        set => _transport = value;
    }

    // Completes when the current delivery loop and every job it sent have stopped; tests and the stop path await it.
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
    // Language is the one the job is written in, which a caller that records it on what it stores passes so the two
    // agree; without it the job takes the active language when it is queued.
    public uint? Submit<TResult>(Job job, Func<TResult, Task> callback, Action<JobOutcome, string> unanswered) where TResult : JobResult =>
        Submit(job, callback, unanswered, null);

    public uint? Submit<TResult>(Job job, Func<TResult, Task> callback, Action<JobOutcome, string> unanswered, SupportedLanguage? language) where TResult : JobResult
    {
        ArgumentNullException.ThrowIfNull(callback);
        ArgumentNullException.ThrowIfNull(unanswered);
        return Enqueue(job, Typed(callback), unanswered, language);
    }

    private uint? Enqueue(Job job, Func<JobResponse, Task> callback, Action<JobOutcome, string>? unanswered, SupportedLanguage? language = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(callback);

        JobRequest request;
        lock (_gate)
        {
            if (_queue.Count + _flights.Count >= MaxPending)
            {
                LogTool.Warning($"JobClient backlog is full ({MaxPending}); dropping a {JobSummary.Kind(job)} job.");
                return null;
            }
            // the id is taken under the lock, so the queue stays ordered by id
            request = new JobRequest((uint)Interlocked.Increment(ref jobCounter), DateTime.UtcNow, language ?? UpdateLanguage.ActiveLanguage, job);
            _ = _queue.AddLast(new PendingJob(request, callback, unanswered));
            Monitor.Enqueued(request);
        }
        _ = _signal.Release();
        return request.JobId;
    }

    // Cancels one job: a queued job is dropped when its turn comes, a job in flight is cancelled on the
    // server through $/cancelRequest. Its callback is never run.
    public void Cancel(uint jobId)
    {
        lock (_gate)
        {
            if (_flights.TryGetValue(jobId, out var flight)) flight.Cancel();
            else _ = _cancelled.Add(jobId);
        }
        _ = _signal.Release();
    }

    // The next job to send when fewer than `limit` are in flight, with its flight's token; jobs cancelled while
    // queued are moved to `dropped` on the way.
    private (PendingJob Job, CancellationToken Flight)? Take(int limit, List<PendingJob> dropped, CancellationToken lifetime)
    {
        lock (_gate)
        {
            while (_queue.First is { } first && _cancelled.Remove(first.Value.Request.JobId))
            {
                dropped.Add(first.Value);
                _queue.RemoveFirst();
            }
            if (_flights.Count >= limit || _queue.First is not { } next) return null;
            _queue.RemoveFirst();
            var flight = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            _flights[next.Value.Request.JobId] = flight;
            return (next.Value, flight.Token);
        }
    }

    // A flight is over: forget its token.
    private void Land(uint jobId)
    {
        lock (_gate)
        {
            if (_flights.Remove(jobId, out var flight)) flight.Dispose();
        }
        _ = _signal.Release();
    }

    // A job the connection dropped goes back ahead of everything queued after it, so the queue keeps its order.
    private void Requeue(PendingJob job)
    {
        lock (_gate)
        {
            var node = _queue.First;
            while (node is not null && node.Value.Request.JobId < job.Request.JobId) node = node.Next;
            _ = node is null ? _queue.AddLast(job) : _queue.AddBefore(node, job);
            Monitor.Requeued(job.Request.JobId);
        }
        Land(job.Request.JobId);
    }

    // The typed form: the callback receives the result case that matches the job kind. Language is the job's, as
    // for Submit.
    public bool AddJob<TResult>(Job job, Func<TResult, Task> callback) where TResult : JobResult => AddJob(job, callback, null);

    public bool AddJob<TResult>(Job job, Func<TResult, Task> callback, SupportedLanguage? language) where TResult : JobResult
    {
        ArgumentNullException.ThrowIfNull(callback);
        return Enqueue(job, Typed(callback), null, language) is not null;
    }

    private static Func<JobResponse, Task> Typed<TResult>(Func<TResult, Task> callback) where TResult : JobResult =>
        response => response.Result is TResult result
            ? callback(result)
            : throw new InvalidOperationException($"job {response.JobId} answered with {response.Result.GetType().Name}, not {typeof(TResult).Name}");

    // Runs for the life of one connection: sends while fewer than the server's limit are in flight, and once the
    // connection is gone (or the client is disabled) waits for every flight to land before it returns.
    private async Task DeliverAsync(IJobTransport transport, CancellationToken token)
    {
        var flights = new List<Task>();
        var dropped = new List<PendingJob>();
        try
        {
            while (transport.IsConnected)
            {
                _ = flights.RemoveAll(t => t.IsCompleted);
                var next = Take(Math.Max(1, transport.MaxConcurrentJobs), dropped, token);
                foreach (var job in dropped)
                {
                    Monitor.Finished(job.Request.JobId, JobOutcome.Cancelled, "cancelled before it was sent");
                    Unanswered(job, JobOutcome.Cancelled, "cancelled before it was sent");
                }
                if (next is { } taken)
                {
                    // started inline up to its first await, so the sends go out in queue order
                    flights.Add(FlyAsync(transport, taken.Job, token, taken.Flight));
                    continue;
                }
                if (dropped.Count > 0)
                {
                    dropped.Clear();
                    continue;
                }
                await _signal.WaitAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // disabled; the flights put their jobs back and whatever is queued waits for the next connection
        }
        await Task.WhenAll(flights).ConfigureAwait(false);
    }

    // One job from send to callback. A job the connection or the client's shutdown cut short is put back in the
    // queue; one cancelled through Cancel, or failed on a live connection, is dropped and reported unanswered.
    private async Task FlyAsync(IJobTransport transport, PendingJob job, CancellationToken lifetime, CancellationToken flight)
    {
        var jobId = job.Request.JobId;
        JobResponse response;
        try
        {
            LogTool.Debug($"JobClient sending job {jobId}");
            Monitor.Sent(jobId);
            response = await transport.SendAsync(job.Request, flight).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested || !transport.IsConnected)
        {
            Requeue(job);
            return;
        }
        catch (OperationCanceledException) when (flight.IsCancellationRequested)
        {
            Land(jobId);
            Monitor.Finished(jobId, JobOutcome.Cancelled, "cancelled on the server");
            Unanswered(job, JobOutcome.Cancelled, "cancelled on the server");
            return;
        }
        catch (Exception ex) when (!transport.IsConnected)
        {
            LogTool.Warning($"Job {jobId} lost its connection ({ex.Message}); it waits for the next one.");
            Requeue(job);
            return;
        }
        catch (Exception ex)
        {
            LogTool.Error($"Error sending job {jobId}: {ex.Message}");
            Land(jobId);
            Monitor.Finished(jobId, JobOutcome.Failed, ex.Message);
            Unanswered(job, JobOutcome.Failed, ex.Message);
            return;
        }
        Land(jobId);
        Monitor.Finished(jobId, JobOutcome.Ok, JobSummary.Result(response.Result));

        using var span = DevLog.Provider.Method($"callback {jobId}");
        try
        {
            await job.Callback(response).ConfigureAwait(false);
        }
        catch (Exception ex) when (span.Fail(ex) || true)
        {
            LogTool.Error($"Error processing job {jobId}: {ex.Message}");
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
        _signal.Dispose();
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
