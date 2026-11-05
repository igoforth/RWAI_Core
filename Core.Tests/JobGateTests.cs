using AICore.Providers;

namespace AICore.Tests;

public class JobGateTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static ProviderStatus Ok => new("test", true, "a", "m");

    [Fact]
    public async Task Admits_up_to_the_limit_at_once()
    {
        var gate = new JobGate(2);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        Task<int> Run(TaskCompletionSource hold) => gate.RunAsync(async () =>
        {
            _ = Interlocked.Increment(ref entered);
            await hold.Task;
            return 1;
        }, _ => false, CancellationToken.None);

        var a = Run(first);
        var b = Run(second);
        var c = Run(third);
        await Task.Delay(50);
        Assert.Equal(2, entered);
        Assert.Equal(2, gate.Running);

        first.SetResult();
        _ = await a.WaitAsync(Timeout);
        await Task.Delay(50);
        Assert.Equal(3, entered);
        second.SetResult();
        third.SetResult();
        await Task.WhenAll(b, c).WaitAsync(Timeout);
        Assert.Equal(0, gate.Running);
    }

    [Fact]
    public async Task A_throttled_failure_makes_the_gate_serial_until_a_job_succeeds()
    {
        var gate = new JobGate(3);
        Assert.Equal(3, gate.Effective);

        _ = await Assert.ThrowsAsync<ProviderException>(() => gate.RunAsync<int>(() => throw new ProviderException("slow down", "", 429), error => JobGate.IsThrottle(error, Ok), CancellationToken.None));
        Assert.True(gate.Serial);
        Assert.Equal(1, gate.Effective);

        _ = await Assert.ThrowsAsync<ProviderException>(() => gate.RunAsync<int>(() => throw new ProviderException("bad", "bad_request", 400), error => JobGate.IsThrottle(error, Ok), CancellationToken.None));
        Assert.True(gate.Serial);

        _ = await gate.RunAsync(() => Task.FromResult(1), _ => false, CancellationToken.None);
        Assert.False(gate.Serial);
        Assert.Equal(3, gate.Effective);
    }

    [Fact]
    public void A_plan_cap_in_the_status_is_a_throttle_and_a_plain_error_is_not()
    {
        var error = new ProviderException("no", "plan_required");
        Assert.True(JobGate.IsThrottle(error, Ok with { Limit = ProviderLimit.PlanCap }));
        Assert.False(JobGate.IsThrottle(error, Ok));
        Assert.False(JobGate.IsThrottle(error, Ok with { Limit = ProviderLimit.Unavailable }));
        Assert.True(JobGate.IsThrottle(new ProviderException("busy", "", 429), Ok));
    }

    [Fact]
    public async Task While_serial_the_second_job_waits_for_the_first()
    {
        var gate = new JobGate(2);
        _ = await Assert.ThrowsAsync<ProviderException>(() => gate.RunAsync<int>(() => throw new ProviderException("slow down", "", 429), _ => true, CancellationToken.None));
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        Task<int> Run() => gate.RunAsync(async () =>
        {
            _ = Interlocked.Increment(ref entered);
            await hold.Task;
            return 1;
        }, _ => false, CancellationToken.None);

        var a = Run();
        var b = Run();
        await Task.Delay(50);
        Assert.Equal(1, entered);
        hold.SetResult();
        await Task.WhenAll(a, b).WaitAsync(Timeout);
        Assert.Equal(2, entered);
        Assert.False(gate.Serial);
    }

    [Fact]
    public async Task A_waiting_job_can_be_cancelled()
    {
        var gate = new JobGate(1);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = gate.RunAsync(async () =>
        {
            await hold.Task;
            return 1;
        }, _ => false, CancellationToken.None);
        using var cts = new CancellationTokenSource();
        var waiting = gate.RunAsync(() => Task.FromResult(2), _ => false, cts.Token);
        await Task.Delay(20);
        await cts.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        hold.SetResult();
        Assert.Equal(1, await first.WaitAsync(Timeout));
        Assert.Equal(0, gate.Running);
    }

    [Fact]
    public void The_limit_is_at_least_one()
    {
        Assert.Equal(1, new JobGate(0).Limit);
        Assert.Equal(1, new JobGate(-3).Effective);
    }
}
