using AICore.Ledger;

namespace AICore.Perception;

// Where the perception hooks hand their events: drops what the player turned off, what has no severity and what
// repeats within the throttle window, and appends the rest to the current game's ledger session. Appending only
// enqueues (LedgerWriter assigns the seq and returns), so a hook never waits on the database and never reads it.
// Game thread only; the throttle starts over with each session, so a reload does not inherit the last game's windows.
// The game nests its own announcements inside the work a hook already records: Pawn.Kill sends the death letter
// and the ideoligion's funeral letter, TryStartMentalState its letter, message and tale, TryExecute the incident's letter
// and tale. Inside an Event scope those letters, messages and tales are folded into the hook's own event instead of
// written beside it (the first letter is kept for the incident's text). Inside a CriticalAlert scope a message is the
// alert announcing itself and is written at EventSeverity.CriticalAlertMessage, throttled by its text over
// EventThrottle.CriticalAlertWindow.
// Inside an Event scope the game's spawns are noted too (Spawned): an incident's raiders, pods and travellers say where
// it happened (SpawnedPlace), and a folded letter keeps where its look targets were (TakeFolded).
public enum CaptureScope
{
    Event,
    CriticalAlert,
}

public sealed class EventFeed(Func<LedgerSession?> session, Func<bool> enabled, EventThrottle? throttle = null)
{
    private readonly EventThrottle throttle = throttle ?? new EventThrottle();
    private readonly HashSet<string> faultedHooks = new(StringComparer.Ordinal);
    private LedgerSession? lastSession;
    private int eventDepth;
    private int alertDepth;
    private readonly List<(EventPlace Place, bool Pawn)> spawned = [];
    private Action<long, EventEnvelope>[] listeners = [];
    private EventPayload.Letter? foldedLetter;
    private EventPlace? foldedPlace;

    // Spawns noted in one Event scope, at most (a big raid's pawns and pods; the rest add nothing to the place).
    public const int MaxSpawns = 64;

    public int Recorded { get; private set; }

    public int Throttled { get; private set; }

    public int Folded { get; private set; }

    // Whether an Event scope is open: the spawn hook's one test before it reads anything.
    public bool Scoped => eventDepth > 0;

    // Tells the listener about every event written, with its seq, on the game thread, in the order they were added (the
    // lull detector's quiet clock, a feature mod's remarks). Disposing the registration removes it.
    public IDisposable Listen(Action<long, EventEnvelope> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        listeners = [.. listeners, listener];
        return new Diagnostics.DevRegistration(() => listeners = [.. listeners.Where(l => !ReferenceEquals(l, listener))]);
    }

    public void Enter(CaptureScope scope)
    {
        if (scope == CaptureScope.Event) eventDepth++;
        else alertDepth++;
    }

    public void Exit(CaptureScope scope)
    {
        if (scope == CaptureScope.Event)
        {
            eventDepth = Math.Max(0, eventDepth - 1);
            if (eventDepth > 0) return;
            foldedLetter = null;
            foldedPlace = null;
            spawned.Clear();
        }
        else
        {
            alertDepth = Math.Max(0, alertDepth - 1);
        }
    }

    // The first letter folded into the current Event scope and where its look targets were, once.
    public (EventPayload.Letter? Letter, EventPlace? Place) TakeFolded()
    {
        var folded = (foldedLetter, foldedPlace);
        foldedLetter = null;
        foldedPlace = null;
        return folded;
    }

    // A thing the game spawned while an Event scope is open: a pawn, or anything else that marks a place (a pod, a chunk).
    public void Spawned(EventPlace place, bool pawn)
    {
        if (eventDepth > 0 && spawned.Count < MaxSpawns) spawned.Add((place, pawn));
    }

    // Where the current scope's spawns are: among its pawns when it spawned any, else among everything it spawned, on
    // the map that holds the most of them (EventPlaces.Center). Null when it spawned nothing.
    public EventPlace? SpawnedPlace()
    {
        if (spawned.Count == 0) return null;
        var pawns = spawned.Where(s => s.Pawn).Select(s => s.Place).ToList();
        return EventPlaces.Center(pawns.Count > 0 ? pawns : [.. spawned.Select(s => s.Place)]);
    }

    // The seq of the appended event, or 0 when it was not recorded.
    public long Record(EventEnvelope envelope, string subject)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(subject);
        if (envelope.Severity <= 0 || !enabled()) return 0;
        if (eventDepth > 0 && envelope.Kind is EventKind.Letter or EventKind.Message or EventKind.Tale)
        {
            if (envelope.Payload is EventPayload.Letter letter && foldedLetter is null)
            {
                foldedLetter = letter;
                foldedPlace = envelope.Place;
            }
            Folded++;
            return 0;
        }
        var criticalAlert = alertDepth > 0 && envelope.Kind == EventKind.Message;
        if (criticalAlert) envelope = envelope with { Severity = EventSeverity.CriticalAlertMessage };
        var current = session();
        if (current is null) return 0;
        if (!ReferenceEquals(current, lastSession))
        {
            throttle.Clear();
            lastSession = current;
        }
        var admitted = criticalAlert
            ? throttle.Admit(envelope.Kind, subject, envelope.Tick, EventThrottle.CriticalAlertWindow)
            : throttle.Admit(envelope.Kind, subject, envelope.Tick);
        if (!admitted)
        {
            Throttled++;
            return 0;
        }
        var seq = current.Append(envelope);
        if (seq > 0)
        {
            Recorded++;
            foreach (var listener in listeners)
            {
                // a listener that throws loses its own work, never the hook's
                try
                {
                    listener(seq, envelope);
                }
                catch (Exception ex)
                {
                    Fault("listener " + (listener.Method.DeclaringType?.Name ?? "?"), ex);
                }
            }
        }
        LogTool.Debug($"Event {seq}: {envelope.Kind} severity {envelope.Severity} '{subject}' at tick {envelope.Tick}, pawns [{string.Join(", ", envelope.Pawns.Select(p => $"{p.Pawn}:{p.Role}"))}]");
        return seq;
    }

    // A hook that threw: logged the first time per hook, so a broken capture cannot flood the log every tick.
    public void Fault(string hook, Exception error)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ArgumentNullException.ThrowIfNull(error);
        if (faultedHooks.Add(hook)) LogTool.Error($"Perception hook {hook} failed and is skipped where it fails again: {error}");
    }
}
