using AICore.Ledger;
using RimWorld;
using Verse;

namespace AICore.Perception;

// Runs the lull rules against the colony and turns each lull into a consolidation job. Tick runs from the
// scheduled task table on the game thread (every few seconds of real time, never per game tick): it reads each free
// colonist's sleep state (the job driver's asleep flag, as RestUtility.Awake reads it) and feeds LullDetector. A lull
// collects the pawn's facts on the game thread, then plans on the thread pool (the memory row and the window, read
// through the session), submits the job, and applies the result back on the game thread, where a result for a
// session that is no longer current is dropped. Pawns are skipped while the server is not Online and catch up at
// their next lull.
public sealed class Consolidator
{
    private readonly LullDetector detector;
    private readonly Func<LedgerSession?> session;
    private readonly Func<bool> online;
    private readonly Func<bool> enabled;
    private readonly JobClient client;
    private LedgerSession? seededFor;

    public Consolidator(LullDetector detector, Func<LedgerSession?> session, Func<bool> online, Func<bool> enabled, JobClient client)
    {
        ArgumentNullException.ThrowIfNull(detector);
        this.detector = detector;
        this.session = session;
        this.online = online;
        this.enabled = enabled;
        this.client = client;
    }

    public LullDetector Detector => detector;

    // A consolidation now, whatever the lull rules say; false when no game, session or server is there for it.
    public bool Consolidate(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (Current.ProgramState != ProgramState.Playing || !enabled() || !online()) return false;
        if (session() is not { } current) return false;
        if (!ReferenceEquals(current, seededFor)) Reseed(current);
        var tick = (long)Find.TickManager.TicksGame;
        detector.Started(pawn.thingIDNumber, tick);
        Start(current, pawn, LullReason.HardCap, tick);
        return true;
    }

    // How many of the pawn's events wait for a consolidation, read from the ledger.
    public int Waiting(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return session() is { } current ? ConsolidationLedger.Plan(current, pawn.thingIDNumber).Count : 0;
    }

    // EventFeed's hook: every pawn on a recorded event perceived it, in whatever role.
    public void Perceived(EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        foreach (var pawn in envelope.Pawns)
            detector.Perceived(pawn.Pawn, envelope.Tick, envelope.Severity);
    }

    public void Tick()
    {
        if (Current.ProgramState != ProgramState.Playing || !enabled()) return;
        var current = session();
        if (current is null) return;
        if (!ReferenceEquals(current, seededFor)) Reseed(current);

        var isOnline = online();
        var tick = (long)Find.TickManager.TicksGame;
        foreach (var pawn in PawnsFinder.AllMaps_FreeColonistsSpawned)
        {
            var asleep = pawn.health.capacities.CanBeAwake && pawn.CurJob is not null && pawn.jobs.curDriver is { asleep: true };
            if (detector.Observe(pawn.thingIDNumber, tick, asleep, isOnline) is { } reason)
                Start(current, pawn, reason, tick);
        }
    }

    // A new session starts the rules over; the ledger's memory rows say when each pawn last consolidated.
    private void Reseed(LedgerSession current)
    {
        seededFor = current;
        detector.Clear();
        _ = Task.Run(() =>
        {
            var ticks = ConsolidationLedger.ConsolidatedTicks(current);
            return GameThread.Perform(() =>
            {
                if (!ReferenceEquals(seededFor, current)) return;
                foreach (var (pawn, tick) in ticks) detector.Seed(pawn, tick);
                LogTool.Debug($"Consolidation: seeded {ticks.Count} pawns from their memory rows");
            });
        });
    }

    private void Start(LedgerSession current, Pawn pawn, LullReason reason, long tick)
    {
        var id = pawn.thingIDNumber;
        var facts = new PawnFacts(
            pawn.LabelShort,
            pawn.ageTracker?.AgeBiologicalYears ?? 0,
            pawn.gender == Gender.None ? null : pawn.gender.GetLabel(),
            [.. pawn.story?.traits?.allTraits?.Select(t => t.LabelCap) ?? []],
            (int)Math.Round((pawn.needs?.mood?.CurLevelPercentage ?? 0.5f) * 100));
        LogTool.Debug($"Consolidation: {facts.Name} ({id}) lull {reason} at tick {tick}");
        _ = Task.Run(() => Submit(current, id, facts, tick));
    }

    private void Submit(LedgerSession current, int pawn, PawnFacts facts, long tick)
    {
        ConsolidationRequest request;
        try
        {
            request = ConsolidationLedger.Plan(current, pawn);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Consolidation for pawn {pawn} could not read the ledger: {ex.Message}");
            _ = GameThread.Perform(() => detector.Failed(pawn));
            return;
        }
        if (request.Count == 0)
        {
            LogTool.Debug($"Consolidation: {facts.Name} ({pawn}) has nothing new since seq {request.SinceSeq}");
            _ = GameThread.Perform(() => detector.Completed(pawn, tick));
            return;
        }

        // the server reads the window from the file, so it must hold every row the window counted
        if (!current.FlushAsync().Wait(TimeSpan.FromSeconds(5)))
            LogTool.Warning("Ledger writer is behind; the consolidation may see fewer events than it counted");
        var job = new Job.Consolidation(current.File.Path, current.Chain, pawn, request.SinceSeq, request.ThroughSeq, ConsolidationLimits.MaxEvents, tick, facts);
        var accepted = client.AddJob<JobResult.Consolidation>(job, result => GameThread.Perform(() =>
        {
            if (!ReferenceEquals(session(), current))
            {
                LogTool.Debug($"Consolidation for pawn {pawn} answered after its game was left; dropped");
                return;
            }
            var scored = ConsolidationLedger.Apply(current, request, result, tick);
            detector.Completed(pawn, tick);
            LogTool.Debug($"Consolidation: {facts.Name} ({pawn}) scored {scored} of {request.Count} events through seq {request.ThroughSeq}; memory: {result.Memory}");
        }));
        if (!accepted) _ = GameThread.Perform(() => detector.Failed(pawn));
        else LogTool.Debug($"Consolidation: {facts.Name} ({pawn}) submitted, {request.Count} events in ({request.SinceSeq}, {request.ThroughSeq}]");
    }
}
