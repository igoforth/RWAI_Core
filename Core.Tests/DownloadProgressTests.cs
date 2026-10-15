namespace AICore.Tests;

public class DownloadProgressTests
{
    [Fact]
    public void Reports_whole_percentages_only_when_they_change()
    {
        var seen = new List<int>();
        var progress = new DownloadProgress([100, 100], seen.Add);

        progress.Report(0, 10);
        progress.Report(0, 10);
        progress.Report(0, 11);
        progress.Report(0, 50);
        progress.Report(1, 100);
        progress.Complete(0);

        Assert.Equal([5, 25, 75, 100], seen);
        Assert.Equal(100, progress.Percent);
    }

    [Fact]
    public void Downloaded_bytes_are_clamped_to_the_item_size()
    {
        var progress = new DownloadProgress([10, 90], _ => { });
        progress.Report(0, 10_000);
        Assert.Equal(10, progress.Percent);
    }

    [Fact]
    public void Content_length_corrects_the_estimate()
    {
        var seen = new List<int>();
        var progress = new DownloadProgress([1000, 1000], seen.Add);
        progress.SetItemSize(0, 3000);
        progress.Report(0, 3000);
        Assert.Equal(75, progress.Percent);
        Assert.Equal([75], seen);
    }

    [Fact]
    public void Percent_never_decreases_during_a_sequential_install()
    {
        var seen = new List<int>();
        var progress = new DownloadProgress([30_000_000, 34_600_000, 103_300_000, 2_390_000_000], seen.Add);
        var sizes = new long[] { 30_000_000, 34_600_000, 103_300_000, 2_390_000_000 };
        for (int item = 0; item < sizes.Length; item++)
        {
            for (long done = 0; done <= sizes[item]; done += sizes[item] / 7)
                progress.Report(item, done);
            progress.Complete(item);
        }
        Assert.Equal(100, seen[^1]);
        Assert.True(seen.Zip(seen.Skip(1)).All(pair => pair.Second > pair.First));
    }

    [Fact]
    public void Empty_total_is_zero_percent()
    {
        var progress = new DownloadProgress([0], _ => { });
        Assert.Equal(0, progress.Percent);
    }
}
