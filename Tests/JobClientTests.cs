namespace AICore.Tests;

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
            r => new JobResponse { JobId = r.JobId, Language = r.Language, ArtDescription = new ArtDescriptionResult(r.ArtDescription!.ThingHash, r.ArtDescription.XmlDef, "Named", "Story") };

        public Task ConnectAsync(CancellationToken token) { Connects++; IsConnected = true; return Task.CompletedTask; }
        public Task DisconnectAsync() { Disconnects++; IsConnected = false; return Task.CompletedTask; }
        public Task<JobResponse> SendAsync(JobRequest request, CancellationToken token) { Sent.Add(request); return Task.FromResult(Reply(request)); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static JobRequest ArtJob(int hash = 7) => new() { ArtDescription = new ArtDescriptionJob(hash, "<xml/>", "Untitled", "Plain") };

    [Fact]
    public async Task Jobs_queue_until_a_transport_is_connected()
    {
        await using var client = new JobClient();
        var delivered = new List<JobResponse>();
        client.AddJob(ArtJob(), r => { delivered.Add(r); return Task.CompletedTask; });
        await client.UpdateRunningStateAsync(true);
        await client.MonitorJobsAsync();
        Assert.Empty(delivered);

        var transport = new FakeTransport();
        client.Transport = transport;
        await client.UpdateRunningStateAsync(true);
        Assert.Equal(1, transport.Connects);
        Assert.Single(transport.Sent);

        await client.MonitorJobsAsync();
        var response = Assert.Single(delivered);
        Assert.Equal("Named", response.ArtDescription!.Title);
        Assert.Equal(7, response.ArtDescription.ThingHash);
    }

    [Fact]
    public async Task AddJob_assigns_id_time_and_language_and_sends_when_connected()
    {
        await using var client = new JobClient { Transport = new FakeTransport() };
        await client.UpdateRunningStateAsync(true);
        var transport = (FakeTransport)client.Transport!;

        var before = DateTime.UtcNow;
        client.AddJob(ArtJob(1), _ => Task.CompletedTask);
        client.AddJob(ArtJob(2), _ => Task.CompletedTask);

        Assert.Equal(2, transport.Sent.Count);
        Assert.All(transport.Sent, r => Assert.NotEqual(0u, r.JobId));
        Assert.NotEqual(transport.Sent[0].JobId, transport.Sent[1].JobId);
        Assert.All(transport.Sent, r => Assert.InRange(r.Time, before, DateTime.UtcNow));
        Assert.All(transport.Sent, r => Assert.Equal(UpdateLanguage.activeLanguage, r.Language));
    }

    [Fact]
    public async Task Each_response_is_delivered_once()
    {
        await using var client = new JobClient { Transport = new FakeTransport() };
        await client.UpdateRunningStateAsync(true);
        var calls = 0;
        client.AddJob(ArtJob(), _ => { calls++; return Task.CompletedTask; });

        await client.MonitorJobsAsync();
        await client.MonitorJobsAsync();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Callback_failure_is_contained()
    {
        await using var client = new JobClient { Transport = new FakeTransport() };
        await client.UpdateRunningStateAsync(true);
        client.AddJob(ArtJob(), _ => throw new InvalidOperationException("boom"));
        var exception = await Record.ExceptionAsync(client.MonitorJobsAsync);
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
