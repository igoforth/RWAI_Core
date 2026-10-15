namespace AICore.Tests;

public class JobMonitorTests
{
    private static JobRequest Art(uint id, string title = "Sculpture") =>
        new(id, DateTime.UtcNow, SupportedLanguage.English, new Job.ArtDescription(7, "<xml/>", title, "Plain"));

    [Fact]
    public void A_job_moves_from_queued_to_in_flight_to_history()
    {
        var monitor = new JobMonitor();
        monitor.Enqueued(Art(1));
        monitor.Enqueued(Art(2, "Grand sculpture"));

        var queued = monitor.Board;
        Assert.Equal([1u, 2u], queued.Queued.Select(e => e.JobId));
        Assert.Null(queued.InFlight);
        Assert.Equal("Art description", queued.Queued[0].Kind);
        Assert.Equal("Grand sculpture", queued.Queued[1].Subject);

        monitor.Sent(1);
        var flying = monitor.Board;
        Assert.Equal([2u], flying.Queued.Select(e => e.JobId));
        Assert.Equal(1u, flying.InFlight!.JobId);
        Assert.NotNull(flying.InFlight.Sent);
        Assert.True(flying.InFlight.Elapsed(DateTime.UtcNow) >= TimeSpan.Zero);

        monitor.Finished(1, JobOutcome.Ok, "Named");
        var done = monitor.Board;
        Assert.Null(done.InFlight);
        var entry = Assert.Single(done.History);
        Assert.Equal(JobOutcome.Ok, entry.Outcome);
        Assert.Equal("Named", entry.Summary);
        Assert.NotNull(entry.Duration);
        Assert.NotSame(queued, done);
        Assert.Same(done, monitor.Board);
    }

    [Fact]
    public void A_queued_job_can_finish_cancelled_and_history_is_bounded_newest_first()
    {
        var monitor = new JobMonitor();
        for (var i = 1u; i <= JobMonitor.HistoryLimit + 5; i++)
        {
            monitor.Enqueued(Art(i));
            monitor.Finished(i, JobOutcome.Cancelled, "dropped");
        }
        monitor.Finished(999, JobOutcome.Failed, "unknown");

        var board = monitor.Board;
        Assert.Empty(board.Queued);
        Assert.Equal(JobMonitor.HistoryLimit, board.History.Count);
        Assert.Equal(JobMonitor.HistoryLimit + 5u, board.History[0].JobId);
        Assert.All(board.History, e => Assert.Null(e.Duration));
    }

    [Fact]
    public void Summaries_name_the_job_and_clip_the_result()
    {
        var facts = new PawnFacts("Ada", 30, "female", [], 5);
        var consolidation = new Job.Consolidation("ledger.db", new Ledger.TimelineChain([("t1", long.MaxValue)]), 42, 0, 10, 40, 1, facts);
        Assert.Equal("Consolidation", JobSummary.Kind(consolidation));
        Assert.Equal("Ada (42)", JobSummary.Subject(consolidation));
        Assert.Equal("2 scored; Ada slept well.", JobSummary.Result(new JobResult.Consolidation(42, 10, [new ScoredEvent(1, 5, "Ordinary", "r"), new ScoredEvent(2, 3, "Fleeting", "r")], "Ada slept\nwell.")));
        Assert.Equal(new string('x', JobSummary.MaxLength) + "…", JobSummary.Clip(new string('x', 300)));
        Assert.Equal("", JobSummary.Clip(null));
    }
}
