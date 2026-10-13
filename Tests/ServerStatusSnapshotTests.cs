namespace AICore.Tests;

public class ServerStatusSnapshotTests
{
    [Theory]
    [InlineData(ServerManager.ServerStatus.Busy, true, true)]
    [InlineData(ServerManager.ServerStatus.Busy, false, false)]
    [InlineData(ServerManager.ServerStatus.Online, true, false)]
    [InlineData(ServerManager.ServerStatus.Offline, false, false)]
    [InlineData(ServerManager.ServerStatus.Error, true, false)]
    public void Progress_shows_only_while_busy_with_a_download(ServerManager.ServerStatus status, bool bootstrapping, bool showsProgress)
    {
        var snapshot = ServerStatusSnapshot.Of(status, "text", bootstrapping);

        Assert.Equal(status, snapshot.Status);
        Assert.Equal("text", snapshot.Text);
        Assert.Equal(showsProgress, snapshot.ShowsProgress);
    }

    [Fact]
    public void Snapshots_compare_by_value()
    {
        Assert.Equal(
            ServerStatusSnapshot.Of(ServerManager.ServerStatus.Online, "AI Server Online", false),
            new ServerStatusSnapshot(ServerManager.ServerStatus.Online, "AI Server Online", false));
    }
}
