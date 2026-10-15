namespace AICore;

public enum JobOutcome
{
    Ok,
    Cancelled,
    Failed,
}

// One job as the Server jobs tab sees it: queued (Sent is null), in flight (Sent set, Finished null) or done.
public sealed record JobEntry(
    uint JobId,
    string Kind,
    string Subject,
    DateTime Queued,
    DateTime? Sent,
    DateTime? Finished,
    JobOutcome? Outcome,
    string? Summary)
{
    public TimeSpan? Duration => Sent is { } sent && Finished is { } finished ? finished - sent : null;

    // How long the job has been waiting or running as of `now`.
    public TimeSpan Elapsed(DateTime now) => now - (Sent ?? Queued);
}

// What the client holds right now: the queue in order, the job on the server, and the newest finished jobs first.
public sealed record JobBoard(IReadOnlyList<JobEntry> Queued, JobEntry? InFlight, IReadOnlyList<JobEntry> History)
{
    public static JobBoard Empty { get; } = new([], null, []);
}

// The client's bookkeeping for the Server jobs tab. JobClient reports each step; readers take a Board, one
// immutable object rebuilt only after a change.
public sealed class JobMonitor
{
    public const int HistoryLimit = 50;

    private readonly Lock gate = new();
    private readonly List<JobEntry> queued = [];
    private readonly LinkedList<JobEntry> history = [];
    private JobEntry? inFlight;
    private JobBoard? board;

    public JobBoard Board
    {
        get
        {
            lock (gate)
            {
                return board ??= new JobBoard([.. queued], inFlight, [.. history]);
            }
        }
    }

    public void Enqueued(JobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            queued.Add(new JobEntry(request.JobId, JobSummary.Kind(request.Job), JobSummary.Subject(request.Job), request.Time, null, null, null, null));
            board = null;
        }
    }

    public void Sent(uint jobId)
    {
        lock (gate)
        {
            var index = queued.FindIndex(e => e.JobId == jobId);
            if (index < 0) return;
            inFlight = queued[index] with { Sent = DateTime.UtcNow };
            queued.RemoveAt(index);
            board = null;
        }
    }

    public void Finished(uint jobId, JobOutcome outcome, string summary)
    {
        lock (gate)
        {
            JobEntry? entry = null;
            if (inFlight?.JobId == jobId)
            {
                entry = inFlight;
                inFlight = null;
            }
            else
            {
                var index = queued.FindIndex(e => e.JobId == jobId);
                if (index >= 0)
                {
                    entry = queued[index];
                    queued.RemoveAt(index);
                }
            }
            if (entry is null) return;
            _ = history.AddFirst(entry with { Finished = DateTime.UtcNow, Outcome = outcome, Summary = summary });
            while (history.Count > HistoryLimit) history.RemoveLast();
            board = null;
        }
    }
}

// How a job and its result read on the tab.
public static class JobSummary
{
    public const int MaxLength = 120;

    public static string Kind(Job job) => job switch
    {
        null => "",
        Job.ArtDescription => "Art description",
        Job.Consolidation => "Consolidation",
        _ => job.GetType().Name,
    };

    public static string Subject(Job job) => job switch
    {
        null => "",
        Job.ArtDescription art => Clip(art.Title),
        Job.Consolidation consolidation => $"{Clip(consolidation.Facts.Name)} ({consolidation.Pawn})",
        _ => "",
    };

    public static string Result(JobResult result) => result switch
    {
        null => "",
        JobResult.ArtDescription art => Clip(art.Title),
        JobResult.Consolidation consolidation => $"{consolidation.Events.Count} scored; {Clip(consolidation.Memory)}",
        _ => result.GetType().Name,
    };

    public static string Clip(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= MaxLength ? line : line[..MaxLength] + "…";
    }
}
