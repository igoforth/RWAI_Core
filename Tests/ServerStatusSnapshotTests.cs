namespace AICore.Tests;

public class ServerStatusSnapshotTests
{
    private static string Plain(ServerStatus status) => status.ToString();

    [Theory]
    [InlineData(RuntimeState.Disabled, ServerStatus.Offline)]
    [InlineData(RuntimeState.CheckingUpdate, ServerStatus.Busy)]
    [InlineData(RuntimeState.Installing, ServerStatus.Busy)]
    [InlineData(RuntimeState.Starting, ServerStatus.Busy)]
    [InlineData(RuntimeState.Online, ServerStatus.Online)]
    [InlineData(RuntimeState.Stopping, ServerStatus.Busy)]
    [InlineData(RuntimeState.Faulted, ServerStatus.Error)]
    public void Each_state_maps_to_one_icon(RuntimeState state, ServerStatus status)
    {
        var snapshot = ServerStatusSnapshot.From(state, 0, Plain);

        Assert.Equal(state, snapshot.State);
        Assert.Equal(status, snapshot.Status);
    }

    [Fact]
    public void Progress_is_part_of_the_text_only_while_installing()
    {
        var installing = ServerStatusSnapshot.From(RuntimeState.Installing, 42, Plain);
        Assert.Equal("Busy 42%", installing.Text);
        Assert.True(installing.ShowsProgress);

        var starting = ServerStatusSnapshot.From(RuntimeState.Starting, 42, Plain);
        Assert.Equal("Busy", starting.Text);
        Assert.False(starting.ShowsProgress);
    }

    [Fact]
    public void Snapshots_compare_by_value()
    {
        Assert.Equal(
            (RuntimeState.Online, ServerStatus.Online, "Online", false),
            (ServerStatusSnapshot.From(RuntimeState.Online, 0, Plain) is var s ? (s.State, s.Status, s.Text, s.ShowsProgress) : default));
    }

    [Fact]
    public void Text_is_not_produced_until_it_is_read()
    {
        var calls = 0;
        var snapshot = ServerStatusSnapshot.From(RuntimeState.Disabled, 0, status => { calls++; return status.ToString(); });

        Assert.Equal(0, calls);
        Assert.Equal("Offline", snapshot.Text);
        Assert.Equal("Offline", snapshot.Text);
        Assert.Equal(1, calls);
    }
}
