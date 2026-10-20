namespace AICore.Tests;

public class JobMonitorTests
{
    private static JobRequest Art(uint id, string title = "Sculpture") =>
        new(id, DateTime.UtcNow, SupportedLanguage.English, new Job.ArtDescription(7, TestArt.Piece, title, "Plain"));

    // A Release build never registers the feed, which is what raises the limit: the monitor keeps the queue and
    // the job in flight but no finished jobs.
    [Fact]
    public void Without_a_history_limit_finished_jobs_are_not_kept()
    {
        var monitor = new JobMonitor();
        monitor.Enqueued(Art(1));
        monitor.Enqueued(Art(2));
        monitor.Sent(1);
        monitor.Finished(1, JobOutcome.Ok, "done");

        var board = monitor.Board;
        Assert.Equal(0, monitor.HistoryLimit);
        Assert.Empty(board.History);
        Assert.Equal(2u, Assert.Single(board.Queued).JobId);
    }

    [Fact]
    public void Lowering_the_limit_trims_the_history()
    {
        var monitor = new JobMonitor { HistoryLimit = 3 };
        for (var i = 1u; i <= 3; i++)
        {
            monitor.Enqueued(Art(i));
            monitor.Finished(i, JobOutcome.Ok, "done");
        }

        monitor.HistoryLimit = 1;

        Assert.Equal(3u, Assert.Single(monitor.Board.History).JobId);
    }

    [Fact]
    public void The_board_the_feed_shows_carries_the_queue_the_job_in_flight_and_the_history()
    {
        var monitor = new JobMonitor { HistoryLimit = JobMonitor.DefaultHistoryLimit };
        monitor.Enqueued(Art(1));
        monitor.Enqueued(Art(2, "Grand sculpture"));
        monitor.Enqueued(Art(3));
        monitor.Sent(1);
        monitor.Finished(1, JobOutcome.Failed, "server gone");
        monitor.Sent(2);

        var board = JobBoardRows.ToDevBoard(monitor.Board, DateTime.UtcNow.AddSeconds(2), connected: true);

        Assert.Equal("1 queued, 1 in flight, 1 finished, connected", board.Status);
        var flying = Assert.Single(board.InFlight);
        Assert.Equal(("2", "Grand sculpture", AICore.Diagnostics.DevBoardOutcome.Pending), (flying.Id, flying.Subject, flying.Outcome));
        Assert.StartsWith("sent ", flying.Time, StringComparison.Ordinal);
        Assert.StartsWith("queued ", Assert.Single(board.Queued).Time, StringComparison.Ordinal);
        var done = Assert.Single(board.History);
        Assert.Equal(("1", AICore.Diagnostics.DevBoardOutcome.Failed, "server gone"), (done.Id, done.Outcome, done.Summary));
        Assert.EndsWith("ms", done.Duration, StringComparison.Ordinal);
        Assert.Equal("0 queued, 0 in flight, 0 finished, no connection", JobBoardRows.ToDevBoard(JobBoard.Empty, DateTime.UtcNow, connected: false).Status);
    }

    [Fact]
    public void Several_jobs_fly_at_once_and_a_requeued_one_returns_ahead_of_later_ones()
    {
        var monitor = new JobMonitor { HistoryLimit = JobMonitor.DefaultHistoryLimit };
        monitor.Enqueued(Art(1));
        monitor.Enqueued(Art(2));
        monitor.Enqueued(Art(3));
        monitor.Sent(1);
        monitor.Sent(2);
        Assert.Equal([1u, 2u], monitor.Board.InFlight.Select(e => e.JobId));

        monitor.Requeued(2);
        monitor.Requeued(1);

        var board = monitor.Board;
        Assert.Empty(board.InFlight);
        Assert.Equal([1u, 2u, 3u], board.Queued.Select(e => e.JobId));
        Assert.All(board.Queued, e => Assert.Null(e.Sent));
    }

    [Fact]
    public void A_job_moves_from_queued_to_in_flight_to_history()
    {
        var monitor = new JobMonitor { HistoryLimit = JobMonitor.DefaultHistoryLimit };
        monitor.Enqueued(Art(1));
        monitor.Enqueued(Art(2, "Grand sculpture"));

        var queued = monitor.Board;
        Assert.Equal([1u, 2u], queued.Queued.Select(e => e.JobId));
        Assert.Empty(queued.InFlight);
        Assert.Equal("Art description", queued.Queued[0].Kind);
        Assert.Equal("Grand sculpture", queued.Queued[1].Subject);

        monitor.Sent(1);
        var flying = monitor.Board;
        Assert.Equal([2u], flying.Queued.Select(e => e.JobId));
        var sent = Assert.Single(flying.InFlight);
        Assert.Equal(1u, sent.JobId);
        Assert.NotNull(sent.Sent);
        Assert.True(sent.Elapsed(DateTime.UtcNow) >= TimeSpan.Zero);

        monitor.Finished(1, JobOutcome.Ok, "Named");
        var done = monitor.Board;
        Assert.Empty(done.InFlight);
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
        var monitor = new JobMonitor { HistoryLimit = JobMonitor.DefaultHistoryLimit };
        for (var i = 1u; i <= JobMonitor.DefaultHistoryLimit + 5; i++)
        {
            monitor.Enqueued(Art(i));
            monitor.Finished(i, JobOutcome.Cancelled, "dropped");
        }
        monitor.Finished(999, JobOutcome.Failed, "unknown");

        var board = monitor.Board;
        Assert.Empty(board.Queued);
        Assert.Equal(JobMonitor.DefaultHistoryLimit, board.History.Count);
        Assert.Equal(JobMonitor.DefaultHistoryLimit + 5u, board.History[0].JobId);
        Assert.All(board.History, e => Assert.Null(e.Duration));
    }

    [Fact]
    public void Summaries_name_the_job_and_clip_the_result()
    {
        var facts = new PawnFacts("Ada", 30, "female", [], 5);
        var consolidation = new Job.Consolidation("ledger.db", new Ledger.TimelineChain([("t1", long.MaxValue)]), 42, 0, 10, 40, 1, facts);
        Assert.Equal("Consolidation", JobSummary.Kind(consolidation));
        Assert.Equal("Ada (42)", JobSummary.Subject(consolidation));
        Assert.Equal("2 scored; Ada slept\nwell.", JobSummary.Result(new JobResult.Consolidation(42, 10, [new ScoredEvent(1, 5, "Ordinary", "r"), new ScoredEvent(2, 3, "Fleeting", "r")], "Ada slept\nwell.")));
        var memory = "Ada " + new string('x', 590) + ".";
        Assert.Equal("1 scored; " + memory, JobSummary.Result(new JobResult.Consolidation(42, 10, [new ScoredEvent(1, 5, "Ordinary", "r")], memory)));
        Assert.Equal(new string('x', JobSummary.MaxLength) + "…", JobSummary.Clip(new string('x', 300)));
        Assert.Equal("", JobSummary.Clip(null));
    }

    [Fact]
    public void Profile_jobs_have_their_own_summaries()
    {
        var facts = new ProfileFacts("Ana", 30, "female", [], Adult: true, BornInColony: false);
        Assert.Equal("Origin", JobSummary.Kind(new Job.Origin(7, facts, "draft")));
        Assert.Equal("Ana (7)", JobSummary.Subject(new Job.Origin(7, facts, "draft")));
        Assert.Equal("Bio tab", JobSummary.Kind(new Job.OriginSplit(7, facts, "Ana grew up.")));
        Assert.Equal("Ana (7)", JobSummary.Subject(new Job.OriginSplit(7, facts, "Ana grew up.")));
        Assert.Equal("Persona", JobSummary.Kind(new Job.Persona(7, facts, "Ana grew up.")));
        var persona = new Profiles.Persona("calm", "terse", "wary", "a home", "fire", "whittles");
        var saga = new Job.Saga("ledger.db", Ledger.TimelineChain.Only("t1"), 7, 12, 1, facts, "Ana grew up.", persona, [], 6);
        Assert.Equal("Saga entry", JobSummary.Kind(saga));
        Assert.Equal("Ana (7), event 12", JobSummary.Subject(saga));
        Assert.Equal("Ana grew up and went to sea.", JobSummary.Result(new JobResult.Origin(7, "Ana grew up and went to sea.")));
        Assert.Equal("Young. / Grown.", JobSummary.Result(new JobResult.OriginSplit(7, "Young.", "Grown.")));
        Assert.Equal("Young.", JobSummary.Result(new JobResult.OriginSplit(7, "Young.", null)));
        Assert.Equal("calm, terse, wary; wants a home; fears fire; whittles", JobSummary.Result(new JobResult.Persona(7, persona)));
        Assert.Equal("Held the gate. (retire 2)", JobSummary.Result(new JobResult.Saga(7, 12, "Held the gate.", 2)));
    }

    [Fact]
    public void Book_and_plate_jobs_name_what_they_describe()
    {
        var book = new Job.BookDescription(3, TestBook.Facts, "Whispers of the Void", "A cracked tome.");
        Assert.Equal("Book description", JobSummary.Kind(book));
        Assert.Equal("Whispers of the Void (tome)", JobSummary.Subject(book));
        Assert.Equal("Bound", JobSummary.Result(new JobResult.BookDescription(3, "Bound", "Blurb.")));
        var plate = new Job.ArtDescription(4, TestArt.Piece with { Deceased = new ArtDeceased("Ana Reed", null, null) }, "Plate", "Plain");
        Assert.Equal("Plate (Ana Reed)", JobSummary.Subject(plate));
        var epitaph = new Job.Epitaph(7, new EpitaphFacts("Ana Reed", null, null, null, null, "grave"));
        Assert.Equal("Epitaph", JobSummary.Kind(epitaph));
        Assert.Equal("Ana Reed (7)", JobSummary.Subject(epitaph));
        var relic = new Job.RelicLegend(12, new RelicFacts("Thorn", "dagger", null), new IdeoFacts("Ashvale", null, [], [], null));
        Assert.Equal("Relic legend", JobSummary.Kind(relic));
        Assert.Equal("Thorn, Ashvale", JobSummary.Subject(relic));
        Assert.Equal("Here rests Ana.", JobSummary.Result(new JobResult.Epitaph(7, "Here rests Ana.")));
    }
}
