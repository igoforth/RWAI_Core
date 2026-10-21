using System.Globalization;
using System.Text;

namespace AICore.Profiles;

// Where one starting pawn's story stands on the new-game screen.
public enum StartingPhase
{
    // its facts changed (or it just appeared) and it waits for them to settle
    Waiting = 0,
    // write_origin is in flight
    Origin = 1,
    // the origin is held and split_origin is in flight
    Split = 2,
    // the origin and its Bio parts are held
    Ready = 3,
    // a step failed; nothing starts again until the player asks
    Failed = 4,
}

// One starting pawn's story: the facts it is written for (Fingerprint), its phase since when, the job in flight, and
// the origin as far as it got (Text from write_origin, the parts once split_origin answered), its names already
// placeholders.
public sealed record StartingStory(string Fingerprint, StartingPhase Phase, DateTime Since, uint? JobId = null, PawnOrigin? Origin = null, string? Error = null)
{
    public bool Writing => Phase is StartingPhase.Origin or StartingPhase.Split;
}

// What a starting pawn's origin is written from, as one comparable string: its backstories, gender, age in years,
// traits, xenotype and genes, and the language the story is written in (the game's). A change to any of them makes the story
// stale. The name is left out: stored text holds the pawn's names as placeholders, so a renamed pawn reads its story
// with the new name and needs no new one.
public static class StartingFingerprint
{
    public static string Of(string? childhood, string? adulthood, string? gender, int age, IEnumerable<string> traits, string? xenotype, IEnumerable<string> genes, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(traits);
        ArgumentNullException.ThrowIfNull(genes);
        var text = new StringBuilder();
        _ = text.Append(childhood ?? "-").Append('|').Append(adulthood ?? "-").Append('|').Append(gender ?? "-").Append('|')
            .Append(age.ToString(CultureInfo.InvariantCulture)).Append('|').AppendJoin(',', traits.Order(StringComparer.Ordinal)).Append('|').Append(xenotype ?? "-")
            .Append('|').AppendJoin(',', genes.Order(StringComparer.Ordinal)).Append('|').Append(((int)language).ToString(CultureInfo.InvariantCulture));
        return text.ToString();
    }
}

// The stories of the pawns on the new-game screen, before any game or ledger exists: which pawn's story to write
// next, the job each one waits on, and the answers, held in memory until the game starts and the founders' origins
// are stored (ProfileService.AdoptOrigin). A pawn is its thingIDNumber (Randomize makes a new pawn, so a new id).
// Observe compares each pawn's facts every frame; a change voids its story and hands back the job to cancel, so a
// late answer never lands on facts it was not written for (every answer names its job, and only the job the story
// waits on is taken). A pawn whose facts come back to ones written for this session gets that story back at once.
// Next starts the selected pawn's story once its facts have held still for Settle, and one other starting pawn's at a
// time once its facts have held still for BackgroundSettle while nothing else is being written. Game thread only.
public sealed class StartingStoryBoard
{
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan BackgroundSettle = TimeSpan.FromSeconds(4);

    // How many finished stories are kept for facts a pawn may come back to (an editor's undo, a backstory flipped back).
    public const int KeptCapacity = 32;

    private readonly Dictionary<int, StartingStory> stories = [];
    private readonly Dictionary<(int Pawn, string Fingerprint), PawnOrigin> kept = [];
    private readonly Queue<(int Pawn, string Fingerprint)> keptOrder = new();

    public int Count => stories.Count;

    public int WritingCount => stories.Values.Count(s => s.Writing);

    public int ReadyCount => stories.Values.Count(s => s.Phase == StartingPhase.Ready);

    public StartingStory? Of(int pawn) => stories.GetValueOrDefault(pawn);

    public IEnumerable<KeyValuePair<int, StartingStory>> All => stories;

    // The pawn's facts now. Returns the job to cancel when the change voided one in flight.
    public uint? Observe(int pawn, string fingerprint, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        if (stories.TryGetValue(pawn, out var story) && string.Equals(story.Fingerprint, fingerprint, StringComparison.Ordinal)) return null;
        stories[pawn] = kept.TryGetValue((pawn, fingerprint), out var origin)
            ? new StartingStory(fingerprint, StartingPhase.Ready, now, Origin: origin)
            : new StartingStory(fingerprint, StartingPhase.Waiting, now);
        return story?.Writing == true ? story.JobId : null;
    }

    // Forgets the pawns no longer on the screen; returns their jobs to cancel.
    public IReadOnlyList<uint> Retain(IReadOnlyCollection<int> pawns)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        var gone = stories.Keys.Where(pawn => !pawns.Contains(pawn)).ToList();
        var cancel = new List<uint>();
        foreach (var pawn in gone)
        {
            if (stories[pawn] is { Writing: true, JobId: { } jobId }) cancel.Add(jobId);
            _ = stories.Remove(pawn);
        }
        return cancel;
    }

    // The pawn whose story starts now, or null: the selected one once settled, else the first of the others in their
    // order once settled, only while nothing is being written. Never more than limit stories in flight.
    public int? Next(int? selected, IReadOnlyList<int> others, DateTime now, int limit)
    {
        ArgumentNullException.ThrowIfNull(others);
        var writing = WritingCount;
        if (writing >= Math.Max(1, limit)) return null;
        if (selected is { } chosen && Due(chosen, now, Settle)) return chosen;
        if (writing > 0 || (selected is { } first && stories.TryGetValue(first, out var own) && own.Phase == StartingPhase.Waiting)) return null;
        foreach (var pawn in others)
        {
            if (pawn != selected && Due(pawn, now, BackgroundSettle)) return pawn;
        }
        return null;
    }

    private bool Due(int pawn, DateTime now, TimeSpan settle) =>
        stories.TryGetValue(pawn, out var story) && story.Phase == StartingPhase.Waiting && now - story.Since >= settle;

    // write_origin went out for the pawn's facts as they stand.
    public bool Started(int pawn, string fingerprint, uint jobId, DateTime now) =>
        Move(pawn, fingerprint, null, story => story with { Phase = StartingPhase.Origin, Since = now, JobId = jobId, Origin = null, Error = null });

    // The origin's answer for job jobId; false (dropped) when the story no longer waits on that job.
    public bool OriginWritten(int pawn, string fingerprint, uint jobId, PawnOrigin origin, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return Move(pawn, fingerprint, jobId, story => story.Phase != StartingPhase.Origin ? null
            : story with { Phase = StartingPhase.Split, Since = now, JobId = null, Origin = origin });
    }

    // split_origin went out for the held origin.
    public bool SplitStarted(int pawn, string fingerprint, uint jobId) =>
        Move(pawn, fingerprint, null, story => story.Phase != StartingPhase.Split || story.JobId is not null ? null : story with { JobId = jobId });

    // The split's answer for job jobId joins the held origin; false when the story no longer waits on that job.
    public bool SplitWritten(int pawn, string fingerprint, uint jobId, PawnOrigin parts, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var moved = Move(pawn, fingerprint, jobId, story => story.Phase != StartingPhase.Split ? null
            : story with { Phase = StartingPhase.Ready, Since = now, JobId = null, Origin = parts });
        if (moved) Keep(pawn, fingerprint, parts);
        return moved;
    }

    // A step failed (jobId null: before any job went out); false when the story no longer waits on it.
    public bool Failed(int pawn, string fingerprint, uint? jobId, string reason, DateTime now) =>
        Move(pawn, fingerprint, jobId, story => story with { Phase = StartingPhase.Failed, Since = now, JobId = null, Error = reason });

    // The player asks again: a failed or finished story waits again, due at once; returns the job to cancel when one was
    // in flight. False when the pawn has no story.
    public bool Retry(int pawn, DateTime now, out uint? cancel)
    {
        cancel = null;
        if (!stories.TryGetValue(pawn, out var story)) return false;
        if (story.Writing) cancel = story.JobId;
        _ = kept.Remove((pawn, story.Fingerprint));
        stories[pawn] = new StartingStory(story.Fingerprint, StartingPhase.Waiting, now - BackgroundSettle);
        return true;
    }

    // The origin held for the pawn's facts now: with its parts once Ready, its text alone while the split is out or
    // after the split failed.
    public PawnOrigin? OriginFor(int pawn, string fingerprint) =>
        stories.TryGetValue(pawn, out var story) && string.Equals(story.Fingerprint, fingerprint, StringComparison.Ordinal) ? story.Origin : null;

    // The stories being written for longer than limit (a lost answer, a server that stopped answering): each is failed,
    // so the player can try again and the others are no longer held back. Returns their jobs to cancel.
    public IReadOnlyList<uint> Overdue(DateTime now, TimeSpan limit)
    {
        var cancel = new List<uint>();
        foreach (var (pawn, story) in stories.Where(s => s.Value.Writing && now - s.Value.Since >= limit).ToList())
        {
            if (story.JobId is { } jobId) cancel.Add(jobId);
            stories[pawn] = story with { Phase = StartingPhase.Failed, Since = now, JobId = null, Error = "no answer in time" };
        }
        return cancel;
    }

    // Everything forgotten; returns the jobs to cancel.
    public IReadOnlyList<uint> Clear()
    {
        var cancel = stories.Values.Where(s => s.Writing && s.JobId is not null).Select(s => s.JobId!.Value).ToList();
        stories.Clear();
        kept.Clear();
        keptOrder.Clear();
        return cancel;
    }

    // Applies change to the pawn's story when it is still for these facts and, with jobId, still waits on that job;
    // change returns null to refuse.
    private bool Move(int pawn, string fingerprint, uint? jobId, Func<StartingStory, StartingStory?> change)
    {
        if (!stories.TryGetValue(pawn, out var story) || !string.Equals(story.Fingerprint, fingerprint, StringComparison.Ordinal)) return false;
        if (jobId is { } id && story.JobId != id) return false;
        if (change(story) is not { } next) return false;
        stories[pawn] = next;
        return true;
    }

    private void Keep(int pawn, string fingerprint, PawnOrigin origin)
    {
        if (kept.TryAdd((pawn, fingerprint), origin)) keptOrder.Enqueue((pawn, fingerprint));
        else kept[(pawn, fingerprint)] = origin;
        while (keptOrder.Count > KeptCapacity) _ = kept.Remove(keptOrder.Dequeue());
    }
}
