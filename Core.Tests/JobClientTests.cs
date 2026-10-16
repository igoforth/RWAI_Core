namespace AICore.Tests;

[Collection("UpdateLanguage")]
public class JobClientTests
{
    private sealed class ConnectingForeverTransport : IJobTransport
    {
        public TaskCompletionSource ConnectStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsConnected => false;
        public async Task ConnectAsync(CancellationToken token)
        {
            ConnectStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<JobResponse> SendAsync(JobRequest request, CancellationToken token) => throw new InvalidOperationException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Disabling_interrupts_a_connect_that_is_still_retrying()
    {
        var transport = new ConnectingForeverTransport();
        await using var client = new JobClient { Transport = transport };
        var connecting = client.UpdateRunningStateAsync(true);
        await transport.ConnectStarted.Task;

        await client.UpdateRunningStateAsync(false).WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class FakeTransport : IJobTransport
    {
        public List<JobRequest> Sent { get; } = [];
        public int Connects { get; private set; }
        public int Disconnects { get; private set; }
        public bool IsConnected { get; private set; }
        public Func<JobRequest, JobResponse> Reply { get; set; } =
            r => new JobResponse(r.JobId, TimeSpan.Zero, r.Language, new JobResult.ArtDescription(((Job.ArtDescription)r.Job).ThingHash, ((Job.ArtDescription)r.Job).XmlDef, "Named", "Story"));

        public Task ConnectAsync(CancellationToken token) { Connects++; IsConnected = true; return Task.CompletedTask; }
        public Task DisconnectAsync() { Disconnects++; IsConnected = false; return Task.CompletedTask; }
        public Task<JobResponse> SendAsync(JobRequest request, CancellationToken token) { Sent.Add(request); return Task.FromResult(Reply(request)); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static Job ArtJob(int hash = 7) => new Job.ArtDescription(hash, "<xml/>", "Untitled", "Plain");

    [Fact]
    public async Task Jobs_queue_until_a_transport_is_connected()
    {
        await using var client = new JobClient();
        var delivered = new TaskCompletionSource<JobResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(), r => { delivered.SetResult(r); return Task.CompletedTask; });
        await client.UpdateRunningStateAsync(true);
        await Task.Delay(50);
        Assert.False(delivered.Task.IsCompleted);

        var transport = new FakeTransport();
        client.Transport = transport;
        await client.UpdateRunningStateAsync(true);
        var response = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, transport.Connects);
        Assert.Single(transport.Sent);
        Assert.Equal("Named", ((JobResult.ArtDescription)response.Result).Title);
        Assert.Equal(7, ((JobResult.ArtDescription)response.Result).ThingHash);
    }

    [Fact]
    public async Task AddJob_assigns_id_time_and_language_and_sends_when_connected()
    {
        await using var client = new JobClient { Transport = new FakeTransport() };
        await client.UpdateRunningStateAsync(true);
        var transport = (FakeTransport)client.Transport!;

        var before = DateTime.UtcNow;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(1), _ => Task.CompletedTask);
        client.AddJob(ArtJob(2), _ => { second.SetResult(); return Task.CompletedTask; });
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, transport.Sent.Count);
        Assert.All(transport.Sent, r => Assert.NotEqual(0u, r.JobId));
        Assert.NotEqual(transport.Sent[0].JobId, transport.Sent[1].JobId);
        Assert.All(transport.Sent, r => Assert.InRange(r.Time, before, DateTime.UtcNow));
        Assert.All(transport.Sent, r => Assert.Equal(UpdateLanguage.ActiveLanguage, r.Language));
    }

    private sealed class HangingTransport : IJobTransport
    {
        public TaskCompletionSource SendStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Hang { get; set; } = true;
        public bool IsConnected { get; private set; }
        public Task ConnectAsync(CancellationToken token) { IsConnected = true; return Task.CompletedTask; }
        public Task DisconnectAsync() { IsConnected = false; return Task.CompletedTask; }
        public async Task<JobResponse> SendAsync(JobRequest request, CancellationToken token)
        {
            if (Hang)
            {
                SendStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return new JobResponse(request.JobId, TimeSpan.Zero, request.Language, new JobResult.ArtDescription(1, "<xml/>", "Named", "Story"));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_monitor_follows_a_job_through_to_its_result()
    {
        await using var client = new JobClient { Transport = new FakeTransport() };
        client.Monitor.HistoryLimit = JobMonitor.DefaultHistoryLimit;
        await client.UpdateRunningStateAsync(true);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(), _ => { done.SetResult(); return Task.CompletedTask; });
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(20);

        var board = client.Monitor.Board;
        Assert.Empty(board.Queued);
        Assert.Empty(board.InFlight);
        var entry = Assert.Single(board.History);
        Assert.Equal(JobOutcome.Ok, entry.Outcome);
        Assert.Equal("Named", entry.Summary);
        Assert.Equal("Untitled", entry.Subject);
    }

    [Fact]
    public async Task A_queued_job_cancelled_before_it_is_sent_is_dropped_without_its_callback()
    {
        await using var client = new JobClient();
        client.Monitor.HistoryLimit = JobMonitor.DefaultHistoryLimit;
        var first = false;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(1), _ => { first = true; return Task.CompletedTask; });
        client.AddJob(ArtJob(2), _ => { second.SetResult(); return Task.CompletedTask; });
        var queued = client.Monitor.Board.Queued[0].JobId;

        client.Cancel(queued);
        var transport = new FakeTransport();
        client.Transport = transport;
        await client.UpdateRunningStateAsync(true);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(20);

        Assert.False(first);
        Assert.Single(transport.Sent);
        var board = client.Monitor.Board;
        Assert.Equal([JobOutcome.Ok, JobOutcome.Cancelled], board.History.Select(e => e.Outcome));
        Assert.Equal(queued, board.History[1].JobId);
    }

    [Fact]
    public async Task The_job_in_flight_is_cancelled_through_the_transport_token()
    {
        var transport = new HangingTransport();
        await using var client = new JobClient { Transport = transport };
        client.Monitor.HistoryLimit = JobMonitor.DefaultHistoryLimit;
        await client.UpdateRunningStateAsync(true);
        var hungCallback = false;
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(1), _ => { hungCallback = true; return Task.CompletedTask; });
        await transport.SendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var flying = Assert.Single(client.Monitor.Board.InFlight);

        transport.Hang = false;
        client.AddJob(ArtJob(2), _ => { next.SetResult(); return Task.CompletedTask; });
        client.Cancel(flying.JobId);
        await next.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(20);

        Assert.False(hungCallback);
        var board = client.Monitor.Board;
        Assert.Empty(board.InFlight);
        Assert.Equal([JobOutcome.Ok, JobOutcome.Cancelled], board.History.Select(e => e.Outcome));
        Assert.Equal("cancelled on the server", board.History[1].Summary);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task A_submitted_job_that_fails_or_is_cancelled_reports_unanswered_instead_of_its_callback()
    {
        var transport = new FakeTransport { Reply = _ => throw new InvalidOperationException("server said no") };
        await using var client = new JobClient { Transport = transport };
        await client.UpdateRunningStateAsync(true);
        var answered = false;
        var failed = new TaskCompletionSource<(JobOutcome, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = client.Submit<JobResult.ArtDescription>(ArtJob(1), _ => { answered = true; return Task.CompletedTask; }, (outcome, reason) => failed.SetResult((outcome, reason)));

        Assert.NotNull(id);
        Assert.Equal((JobOutcome.Failed, "server said no"), await failed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(answered);

        var hanging = new HangingTransport();
        await using var other = new JobClient { Transport = hanging };
        await other.UpdateRunningStateAsync(true);
        var cancelled = new TaskCompletionSource<JobOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var flying = other.Submit<JobResult.ArtDescription>(ArtJob(2), _ => Task.CompletedTask, (outcome, _) => cancelled.SetResult(outcome));
        await hanging.SendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        other.Cancel(flying!.Value);
        Assert.Equal(JobOutcome.Cancelled, await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Each_response_is_delivered_once()
    {
        await using var client = new JobClient { Transport = new FakeTransport() };
        await client.UpdateRunningStateAsync(true);
        var calls = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(), _ => { calls++; done.TrySetResult(); return Task.CompletedTask; });
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Callback_failure_is_contained()
    {
        await using var client = new JobClient { Transport = new FakeTransport() };
        await client.UpdateRunningStateAsync(true);
        var after = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(), _ => throw new InvalidOperationException("boom"));
        client.AddJob(ArtJob(2), _ => { after.SetResult(); return Task.CompletedTask; });
        var exception = await Record.ExceptionAsync(() => after.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(exception);
    }

    [Fact]
    public async Task Disabling_disconnects_the_transport()
    {
        var transport = new FakeTransport();
        await using var client = new JobClient { Transport = transport };
        await client.UpdateRunningStateAsync(true);
        Assert.True(client.IsConnected);

        await client.UpdateRunningStateAsync(false);
        Assert.Equal(1, transport.Disconnects);
        Assert.False(client.IsConnected);
        Assert.True(client.Delivery.IsCompleted);

        await client.UpdateRunningStateAsync(true);
        Assert.Equal(2, transport.Connects);
    }

    [Fact]
    public void Backlog_is_bounded_while_no_transport_exists()
    {
        var client = new JobClient();
        for (int i = 0; i < JobClient.MaxPending; i++)
            Assert.True(client.AddJob(ArtJob(i), _ => Task.CompletedTask));

        Assert.False(client.AddJob(ArtJob(JobClient.MaxPending), _ => Task.CompletedTask));
    }

    [Fact]
    public void AddJob_rejects_null_arguments()
    {
        var client = new JobClient();
        Assert.Throws<ArgumentNullException>(() => client.AddJob(null!, _ => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => client.AddJob(ArtJob(), null!));
    }
}

public class JobClientConcurrencyTests
{
    // Each send waits until its job is released or failed; the transport counts how many run at once.
    private sealed class GatedTransport(int limit) : IJobTransport
    {
        private readonly Lock gate = new();
        private readonly Dictionary<int, TaskCompletionSource<bool>> releases = [];
        private int running;

        public bool IsConnected { get; set; } = true;
        public int MaxConcurrentJobs => limit;
        public int Peak { get; private set; }
        public List<int> Sent { get; } = [];
        public int Running { get { lock (gate) return running; } }

        public Task ConnectAsync(CancellationToken token) { IsConnected = true; return Task.CompletedTask; }
        public Task DisconnectAsync() { IsConnected = false; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private TaskCompletionSource<bool> Release(int hash)
        {
            lock (gate)
            {
                if (!releases.TryGetValue(hash, out var release))
                    releases[hash] = release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                return release;
            }
        }

        public void Answer(int hash) => Release(hash).TrySetResult(true);
        public void Fail(int hash) => Release(hash).TrySetResult(false);

        public async Task WaitForSends(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                lock (gate) if (Sent.Count >= count) return;
                if (DateTime.UtcNow > deadline) throw new TimeoutException($"only {Sent.Count} of {count} sends started");
                await Task.Delay(5);
            }
        }

        public async Task<JobResponse> SendAsync(JobRequest request, CancellationToken token)
        {
            var art = (Job.ArtDescription)request.Job;
            var release = Release(art.ThingHash);
            lock (gate)
            {
                Sent.Add(art.ThingHash);
                running++;
                Peak = Math.Max(Peak, running);
            }
            try
            {
                if (!await release.Task.WaitAsync(token)) throw new IOException("connection lost");
                return new JobResponse(request.JobId, TimeSpan.Zero, request.Language, new JobResult.ArtDescription(art.ThingHash, "", "t", "d"));
            }
            finally
            {
                lock (gate) running--;
            }
        }
    }

    private static Job ArtJob(int hash) => new Job.ArtDescription(hash, "<xml/>", "Untitled", "Plain");

    [Fact]
    public async Task No_more_jobs_fly_than_the_server_answers_at_once()
    {
        var transport = new GatedTransport(2);
        await using var client = new JobClient { Transport = transport };
        var answered = new System.Collections.Concurrent.ConcurrentBag<int>();
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        for (var hash = 1; hash <= 4; hash++)
            client.AddJob(ArtJob(hash), r => { answered.Add(((JobResult.ArtDescription)r.Result).ThingHash); if (answered.Count == 4) all.SetResult(); return Task.CompletedTask; });

        await client.UpdateRunningStateAsync(true);
        await transport.WaitForSends(2);
        await Task.Delay(50);
        Assert.Equal([1, 2], transport.Sent);
        Assert.Equal(2, client.Monitor.Board.InFlight.Count);

        // the second answers first: its callback runs at once and the third takes its place
        transport.Answer(2);
        await transport.WaitForSends(3);
        Assert.Equal(3, transport.Sent[2]);
        foreach (var hash in new[] { 1, 3, 4 }) transport.Answer(hash);
        await all.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, transport.Peak);
        Assert.Equal([1, 2, 3, 4], answered.Order());
    }

    [Fact]
    public async Task Cancel_reaches_the_one_in_flight_job_it_names()
    {
        var transport = new GatedTransport(2);
        await using var client = new JobClient { Transport = transport };
        client.Monitor.HistoryLimit = JobMonitor.DefaultHistoryLimit;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<JobOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstId = client.Submit<JobResult.ArtDescription>(ArtJob(1), _ => { first.SetResult(); return Task.CompletedTask; }, (_, _) => first.SetException(new InvalidOperationException("unanswered")));
        var secondId = client.Submit<JobResult.ArtDescription>(ArtJob(2), _ => Task.CompletedTask, (outcome, _) => second.SetResult(outcome));
        await client.UpdateRunningStateAsync(true);
        await transport.WaitForSends(2);

        client.Cancel(secondId!.Value);

        Assert.Equal(JobOutcome.Cancelled, await second.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(20);
        Assert.Equal(firstId, Assert.Single(client.Monitor.Board.InFlight).JobId);
        transport.Answer(1);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_dropped_connection_puts_every_job_in_flight_back_at_the_front_in_order()
    {
        var transport = new GatedTransport(2);
        await using var client = new JobClient { Transport = transport };
        var answered = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        for (var hash = 1; hash <= 3; hash++)
            client.AddJob(ArtJob(hash), r => { answered.Enqueue(((JobResult.ArtDescription)r.Result).ThingHash); if (answered.Count == 3) all.SetResult(); return Task.CompletedTask; });
        await client.UpdateRunningStateAsync(true);
        await transport.WaitForSends(2);

        transport.IsConnected = false;
        transport.Fail(2);
        transport.Fail(1);
        await client.Delivery.WaitAsync(TimeSpan.FromSeconds(5));

        var board = client.Monitor.Board;
        Assert.Empty(board.InFlight);
        Assert.Equal(3, board.Queued.Count);
        Assert.True(board.Queued.Select(e => e.JobId).SequenceEqual(board.Queued.Select(e => e.JobId).Order()));
        Assert.Empty(answered);

        var reconnected = new GatedTransport(2);
        client.Transport = reconnected;
        await client.UpdateRunningStateAsync(true);
        await reconnected.WaitForSends(2);
        Assert.Equal([1, 2], reconnected.Sent);
        foreach (var hash in new[] { 1, 2, 3 }) reconnected.Answer(hash);
        await all.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([1, 2, 3], reconnected.Sent);
    }
}

public class JobClientDeliveryTests
{
    private sealed class FlakyTransport : IJobTransport
    {
        public bool IsConnected { get; set; } = true;
        public int Sends { get; private set; }
        public Task ConnectAsync(CancellationToken token) { IsConnected = true; return Task.CompletedTask; }
        public Task DisconnectAsync() { IsConnected = false; return Task.CompletedTask; }
        public Task<JobResponse> SendAsync(JobRequest request, CancellationToken token)
        {
            Sends++;
            var art = (Job.ArtDescription)request.Job;
            if (art.ThingHash == 1) throw new IOException("lost");
            return Task.FromResult(new JobResponse(request.JobId, TimeSpan.Zero, request.Language, new JobResult.ArtDescription(art.ThingHash, "", "t", "d")));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static Job ArtJob(int hash) => new Job.ArtDescription(hash, "<xml/>", "Untitled", "Plain");

    [Fact]
    public async Task A_failed_send_on_a_live_connection_drops_that_job_and_continues()
    {
        var transport = new FlakyTransport();
        await using var client = new JobClient { Transport = transport };
        var delivered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(1), _ => Task.CompletedTask);
        client.AddJob(ArtJob(2), r => { delivered.SetResult(((JobResult.ArtDescription)r.Result).ThingHash); return Task.CompletedTask; });

        await client.UpdateRunningStateAsync(true);

        Assert.Equal(2, await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, transport.Sends);
    }

    [Fact]
    public async Task A_lost_connection_ends_delivery_and_keeps_the_rest_queued()
    {
        var transport = new FlakyTransport();
        await using var client = new JobClient { Transport = transport };
        await client.UpdateRunningStateAsync(true);
        transport.IsConnected = false;
        var delivered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AddJob(ArtJob(1), _ => Task.CompletedTask);
        client.AddJob(ArtJob(2), r => { delivered.SetResult(((JobResult.ArtDescription)r.Result).ThingHash); return Task.CompletedTask; });
        await client.Delivery.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(delivered.Task.IsCompleted);

        await client.UpdateRunningStateAsync(true); // reconnect: the untouched job is still queued

        Assert.Equal(2, await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
