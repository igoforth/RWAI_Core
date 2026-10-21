using System.Globalization;
using AICore.Diagnostics;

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

// What the client holds right now: the queue in order, the jobs on the server in the order they were sent, and the
// newest finished jobs first.
public sealed record JobBoard(IReadOnlyList<JobEntry> Queued, IReadOnlyList<JobEntry> InFlight, IReadOnlyList<JobEntry> History)
{
    public static JobBoard Empty { get; } = new([], [], []);
}

// The client's bookkeeping for the Server jobs tab. JobClient reports each step; readers take a Board, one
// immutable object rebuilt only after a change. Finished jobs are kept only while HistoryLimit is above 0, which
// the feed's registration sets in a Debug build.
public sealed class JobMonitor
{
    public const int DefaultHistoryLimit = 50;

    private int historyLimit;

    private readonly Lock gate = new();
    private readonly List<JobEntry> queued = [];
    private readonly List<JobEntry> inFlight = [];
    private readonly LinkedList<JobEntry> history = [];
    private JobBoard? board;

    // How many finished jobs the board keeps, newest first; 0 keeps none.
    public int HistoryLimit
    {
        get => historyLimit;
        set
        {
            lock (gate)
            {
                historyLimit = Math.Max(0, value);
                while (history.Count > historyLimit) history.RemoveLast();
                board = null;
            }
        }
    }

    public JobBoard Board
    {
        get
        {
            lock (gate)
            {
                return board ??= new JobBoard([.. queued], [.. inFlight], [.. history]);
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
            inFlight.Add(queued[index] with { Sent = DateTime.UtcNow });
            queued.RemoveAt(index);
            board = null;
        }
    }

    // A job whose connection dropped goes back to the queue, ahead of every job queued after it.
    public void Requeued(uint jobId)
    {
        lock (gate)
        {
            var index = inFlight.FindIndex(e => e.JobId == jobId);
            if (index < 0) return;
            var entry = inFlight[index] with { Sent = null };
            inFlight.RemoveAt(index);
            var at = queued.FindIndex(e => e.JobId > jobId);
            queued.Insert(at < 0 ? queued.Count : at, entry);
            board = null;
        }
    }

    public void Finished(uint jobId, JobOutcome outcome, string summary)
    {
        lock (gate)
        {
            if ((Take(inFlight, jobId) ?? Take(queued, jobId)) is not { } entry) return;
            if (historyLimit > 0)
            {
                _ = history.AddFirst(entry with { Finished = DateTime.UtcNow, Outcome = outcome, Summary = summary });
                while (history.Count > historyLimit) history.RemoveLast();
            }
            board = null;
        }
    }

    private static JobEntry? Take(List<JobEntry> entries, uint jobId)
    {
        var index = entries.FindIndex(e => e.JobId == jobId);
        if (index < 0) return null;
        var entry = entries[index];
        entries.RemoveAt(index);
        return entry;
    }
}

// How a job and its result read on the tab. A subject is clipped; a result or failure keeps its whole text (the
// memory a consolidation wrote, the server's error), which the board truncates to its column and shows whole on hover.
public static class JobSummary
{
    public const int MaxLength = 120;

    public static string Kind(Job job) => job switch
    {
        null => "",
        Job.ArtDescription => "Art description",
        Job.BookDescription => "Book description",
        Job.Epitaph => "Epitaph",
        Job.RelicLegend => "Relic legend",
        Job.Consolidation => "Consolidation",
        Job.Origin => "Origin",
        Job.OriginSplit => "Bio tab",
        Job.Persona => "Persona",
        Job.Saga => "Saga entry",
        Job.Conversation => "Conversation",
        Job.Translation => "Translation",
        _ => job.GetType().Name,
    };

    public static string Subject(Job job) => job switch
    {
        null => "",
        Job.ArtDescription art => Clip(art.Piece.Deceased is { } deceased ? $"{art.Title} ({deceased.Name})" : art.Title),
        Job.BookDescription book => Clip($"{book.Title} ({book.Book.Kind})"),
        Job.Epitaph epitaph => $"{Clip(epitaph.Facts.Name)} ({epitaph.Pawn})",
        Job.RelicLegend legend => Clip($"{legend.Relic.Name}, {legend.Ideo.Name}"),
        Job.Consolidation consolidation => $"{Clip(consolidation.Facts.Name)} ({consolidation.Pawn})",
        Job.Origin origin => $"{Clip(origin.Facts.Name)} ({origin.Pawn})",
        Job.OriginSplit split => $"{Clip(split.Facts.Name)} ({split.Pawn})",
        Job.Persona persona => $"{Clip(persona.Facts.Name)} ({persona.Pawn})",
        Job.Saga saga => $"{Clip(saga.Facts.Name)} ({saga.Pawn}), event {saga.EventSeq}",
        Job.Conversation conversation => Clip($"{conversation.Trigger.Def ?? conversation.Trigger.Kind}: {string.Join(", ", conversation.Speakers.Select(s => s.Name))}"),
        Job.Translation translation => Clip($"{translation.Name} ({translation.Pawn}), {translation.Texts.Count} texts"),
        _ => "",
    };

    public static string Result(JobResult result) => result switch
    {
        null => "",
        JobResult.ArtDescription art => art.Title ?? "",
        JobResult.BookDescription book => book.Title ?? "",
        JobResult.Epitaph epitaph => epitaph.Text,
        JobResult.RelicLegend legend => legend.Text,
        JobResult.Consolidation consolidation => $"{consolidation.Events.Count} scored; {consolidation.Memory}",
        JobResult.Origin origin => origin.Text,
        JobResult.OriginSplit split => split.Adulthood is { } adulthood ? $"{split.Childhood} / {adulthood}" : split.Childhood,
        JobResult.Persona persona => $"{persona.Value.Temperament}, {persona.Value.Speech}, {persona.Value.Outlook}; wants {string.Join(" / ", persona.Value.Wants.Select(w => w.Text))}; fears {string.Join(" / ", persona.Value.Fears.Select(f => f.Text))}; {persona.Value.Habit.Text}",
        JobResult.Saga saga => saga.Retire is { } retire ? $"{saga.Text} (retire {retire})" : saga.Text,
        JobResult.Conversation conversation => $"{string.Join(" / ", conversation.Lines.Select(l => l.Text))}; {conversation.Escalation}",
        JobResult.Translation translation => string.Join(" / ", translation.Texts.Select(t => $"{t.Key}: {t.Value}")),
        _ => result.GetType().Name,
    };

    public static string Clip(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= MaxLength ? line : line[..MaxLength] + "…";
    }
}

// The Server jobs tab as the feed draws it: AICore registers a board that reads the monitor through this.
public static class JobBoardRows
{
    public static DevBoard ToDevBoard(JobBoard board, DateTime now, bool connected)
    {
        ArgumentNullException.ThrowIfNull(board);
        var status = $"{board.Queued.Count.ToString(CultureInfo.InvariantCulture)} queued, {board.InFlight.Count.ToString(CultureInfo.InvariantCulture)} in flight, {board.History.Count.ToString(CultureInfo.InvariantCulture)} finished, {(connected ? "connected" : "no connection")}";
        return new DevBoard(
            [.. board.Queued.Select(e => Row(e, now))],
            [.. board.InFlight.Select(e => Row(e, now))],
            [.. board.History.Select(e => Row(e, now))],
            status);
    }

    // A pending job shows when it was queued or sent and how long it has waited or run; a finished one its
    // duration, outcome and result.
    public static DevBoardRow Row(JobEntry entry, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var id = entry.JobId.ToString(CultureInfo.InvariantCulture);
        if (entry.Outcome is { } outcome)
        {
            return new DevBoardRow(id, entry.Kind, entry.Subject, Clock(entry.Finished ?? now),
                entry.Duration is { } duration ? DevLogExport.Duration(duration) : "", Outcome(outcome), entry.Summary ?? "");
        }
        var when = (entry.Sent is null ? "queued " : "sent ") + Clock(entry.Sent ?? entry.Queued);
        return new DevBoardRow(id, entry.Kind, entry.Subject, when, DevLogExport.Duration(entry.Elapsed(now)), DevBoardOutcome.Pending, "");
    }

    private static string Clock(DateTime utc) => utc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static DevBoardOutcome Outcome(JobOutcome outcome) => outcome switch
    {
        JobOutcome.Ok => DevBoardOutcome.Ok,
        JobOutcome.Cancelled => DevBoardOutcome.Cancelled,
        _ => DevBoardOutcome.Failed,
    };
}
