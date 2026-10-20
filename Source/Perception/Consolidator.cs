using AICore.Ledger;
using AICore.Profiles;
using RimWorld;
using Verse;

namespace AICore.Perception;

// Runs the lull rules against the colony and turns each lull into a consolidation job. Tick runs from the
// scheduled task table on the game thread (every few seconds of real time, never per game tick): it reads each free
// colonist's sleep state (the job driver's asleep flag, as RestUtility.Awake reads it) and feeds LullDetector. A lull
// collects the pawn's facts on the game thread, then plans on the thread pool (the memory row and the window, read
// through the session), submits the job, and applies the result back on the game thread, where a result for a
// session that is no longer current is dropped. Pawns are skipped while the server is not Online and catch up at
// their next lull. The job carries the current names of the placeholders the server will read in the pawn's rows, and
// the reasons and memory are stored with the names the job had replaced by placeholders (GameNames.ForJob over the
// window's people and those placeholders).
public sealed class Consolidator
{
    private readonly LullDetector detector;
    private readonly Func<LedgerSession?> session;
    private readonly Func<bool> online;
    private readonly Func<bool> enabled;
    private readonly JobClient client;
    private readonly Dictionary<int, Rebuild> rebuilds = [];
    private LedgerSession? seededFor;

    // A run that re-sorts one pawn's history from the start, one window after another. Game thread state, except
    // Cancelled, which the submitting worker reads.
    private sealed class Rebuild(LedgerSession session, int pawn, PawnFacts facts, long tick, IReadOnlyList<ConsolidationRequest> windows)
    {
        public LedgerSession Session { get; } = session;
        public int Pawn { get; } = pawn;
        public PawnFacts Facts { get; } = facts;
        public long Tick { get; } = tick;
        public IReadOnlyList<ConsolidationRequest> Windows { get; } = windows;
        public int Done { get; set; }
        public uint? JobId { get; set; }
        public volatile bool Cancelled;
    }

    // Where one pawn's rebuild stands: its windows and how many are applied.
    public sealed record RebuildProgress(int Windows, int Done);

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

    // Runs the job once the pawn's stored parts are in the current language (the server reads them from the ledger
    // as the anchors, so a part in another language is translated and stored first); without it the job goes at once.
    // Game thread.
    public Action<int, Action>? Prepare { get; set; }

    // Called on the game thread after a lull's consolidation is applied, with the pawn and the event SagaRules.Candidate
    // picked from it (one the pawn would tell its grandchildren about); a rebuild re-sorts old history and never calls it.
    public Action<int, long>? Remarkable { get; set; }

    // A consolidation now, whatever the lull rules say; false when no game, session or server is there for it, or the
    // pawn already has a consolidation or rebuild in flight (jobs answer in any order once the server runs several at
    // once, so one pawn never has two).
    public bool Consolidate(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (Current.ProgramState != ProgramState.Playing || !enabled() || !online()) return false;
        if (session() is not { } current) return false;
        if (rebuilds.ContainsKey(pawn.thingIDNumber) || detector.InFlight(pawn.thingIDNumber)) return false;
        if (!ReferenceEquals(current, seededFor)) Reseed(current);
        var tick = (long)Find.TickManager.TicksGame;
        detector.Started(pawn.thingIDNumber, tick);
        Start(current, pawn, LullReason.HardCap, tick);
        return true;
    }

    // Re-sorts the pawn's whole history: windows of up to ConsolidationLimits.MaxEvents events oldest first, from
    // seq 0 through the pawn's newest event now, each an ordinary consolidation marked Rebuild so only what this run
    // wrote anchors it, applied as usual (new salience rows and a new memory row per window; nothing is overwritten,
    // the newest visible row wins). No lull fires for the pawn while it runs. Returns the window count (0 when the
    // pawn has no events), or null when no game, session or server is there, or a rebuild or consolidation of the pawn
    // is in flight: its windows go one at a time, each sent from the previous one's answer, and never beside another
    // job for the pawn, since jobs answer in any order once the server runs several at once.
    // Game thread.
    public int? Reconsolidate(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (Current.ProgramState != ProgramState.Playing || !enabled() || !online()) return null;
        if (session() is not { } current) return null;
        var id = pawn.thingIDNumber;
        if (rebuilds.ContainsKey(id) || detector.InFlight(id)) return null;
        if (!ReferenceEquals(current, seededFor)) Reseed(current);
        var tick = (long)Find.TickManager.TicksGame;
        var windows = ConsolidationLedger.PlanRebuild(current, id);
        if (windows.Count == 0) return 0;
        var run = new Rebuild(current, id, Facts(pawn), tick, windows);
        rebuilds[id] = run;
        detector.Hold(id, tick);
        LogTool.Debug($"Consolidation: rebuilding {run.Facts.Name} ({id}) from the start in {windows.Count} windows through seq {windows[^1].ThroughSeq}");
        Prepared(id, () => _ = Task.Run(() => SubmitWindow(run)));
        return windows.Count;
    }

    // Stops a pawn's rebuild: the window in flight is cancelled on the server and no further window is sent. The
    // windows already applied stay. False when none is running.
    public bool CancelReconsolidation(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (!rebuilds.TryGetValue(pawn.thingIDNumber, out var run)) return false;
        run.Cancelled = true;
        if (run.JobId is { } jobId) client.Cancel(jobId);
        return true;
    }

    public RebuildProgress? Rebuilding(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return rebuilds.TryGetValue(pawn.thingIDNumber, out var run) ? new RebuildProgress(run.Windows.Count, run.Done) : null;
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
            // memories are part of the profile: a race that gets none (RWAIProfileExtension) is not consolidated
            if (!ProfileService.Eligible(pawn)) continue;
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

    private static PawnFacts Facts(Pawn pawn) => new(
        pawn.LabelShort,
        pawn.ageTracker?.AgeBiologicalYears ?? 0,
        pawn.gender == Gender.None ? null : pawn.gender.GetLabel(),
        [.. pawn.story?.traits?.allTraits?.Select(t => t.LabelCap) ?? []],
        (int)Math.Round((pawn.needs?.mood?.CurLevelPercentage ?? 0.5f) * 100));

    // Worker: sends the run's next window once the file holds everything the window before it wrote, since the
    // server reads that memory row and those scores as the anchors.
    private void SubmitWindow(Rebuild run)
    {
        if (run.Cancelled)
        {
            _ = GameThread.Perform(() => EndRebuild(run, "cancelled"));
            return;
        }
        ConsolidationRequest request;
        JobNames names;
        try
        {
            var window = run.Windows[run.Done];
            request = window with { Previous = ConsolidationLedger.RebuiltSoFar(run.Session, window) };
            if (!run.Session.FlushAsync().Wait(TimeSpan.FromSeconds(5)))
                LogTool.Warning("Ledger writer is behind; the rebuild window may be anchored on less than the run wrote");
            names = JobNames.Read(run.Session, run.Pawn, request, run.Tick, rebuild: true);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Consolidation rebuild for pawn {run.Pawn} could not read the ledger: {ex.Message}");
            _ = GameThread.Perform(() => EndRebuild(run, "the ledger could not be read"));
            return;
        }
        var job = new Job.Consolidation(run.Session.File.Path, run.Session.Chain, run.Pawn, request.SinceSeq, request.ThroughSeq, ConsolidationLimits.MaxEvents, run.Tick, run.Facts, Rebuild: true, names.Current);
        var language = UpdateLanguage.ActiveLanguage;
        var jobId = client.Submit<JobResult.Consolidation>(
            job,
            result => GameThread.Perform(() => ApplyWindow(run, request, result, names, language)),
            (outcome, reason) => _ = GameThread.Perform(() => EndRebuild(run, $"{outcome}: {reason}")),
            language);
        if (jobId is null)
        {
            _ = GameThread.Perform(() => EndRebuild(run, "the job backlog is full"));
            return;
        }
        _ = GameThread.Perform(() => { run.JobId = jobId; });
        LogTool.Debug($"Consolidation: rebuild of {run.Facts.Name} ({run.Pawn}) window {run.Done + 1} of {run.Windows.Count} submitted, {request.Count} events in ({request.SinceSeq}, {request.ThroughSeq}]");
    }

    private void ApplyWindow(Rebuild run, ConsolidationRequest request, JobResult.Consolidation result, JobNames names, SupportedLanguage language)
    {
        run.JobId = null;
        if (!ReferenceEquals(session(), run.Session))
        {
            EndRebuild(run, "its game was left");
            return;
        }
        var scored = ConsolidationLedger.Apply(run.Session, request, result, run.Tick, names.Set(run.Pawn), language);
        run.Done++;
        LogTool.Debug($"Consolidation: rebuild of {run.Facts.Name} ({run.Pawn}) window {run.Done} of {run.Windows.Count} scored {scored} of {request.Count} events through seq {request.ThroughSeq}; memory: {result.Memory}");
        if (run.Done == run.Windows.Count) EndRebuild(run, null);
        else _ = Task.Run(() => SubmitWindow(run));
    }

    // Ends a run: completed when stopped is null, else stopped for that reason with the windows applied so far kept.
    private void EndRebuild(Rebuild run, string? stopped)
    {
        if (!rebuilds.TryGetValue(run.Pawn, out var known) || !ReferenceEquals(known, run)) return;
        _ = rebuilds.Remove(run.Pawn);
        var tick = Current.ProgramState == ProgramState.Playing ? (long)Find.TickManager.TicksGame : run.Tick;
        detector.Release(run.Pawn, tick, completed: stopped is null);
        if (stopped is null) LogTool.Message($"Consolidation: rebuilt {run.Facts.Name}'s memories from the start in {run.Windows.Count} windows");
        else LogTool.Warning($"Consolidation: rebuild of {run.Facts.Name} ({run.Pawn}) stopped after {run.Done} of {run.Windows.Count} windows, {stopped}");
    }

    private void Start(LedgerSession current, Pawn pawn, LullReason reason, long tick)
    {
        var id = pawn.thingIDNumber;
        var facts = Facts(pawn);
        LogTool.Debug($"Consolidation: {facts.Name} ({id}) lull {reason} at tick {tick}");
        Prepared(id, () => _ = Task.Run(() => Submit(current, id, facts, tick)));
    }

    private void Prepared(int pawn, Action run)
    {
        if (Prepare is { } prepare) prepare(pawn, run);
        else run();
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
        JobNames names;
        try
        {
            names = JobNames.Read(current, pawn, request, tick, rebuild: false);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Consolidation for pawn {pawn} could not read the ledger: {ex.Message}");
            _ = GameThread.Perform(() => detector.Failed(pawn));
            return;
        }
        var job = new Job.Consolidation(current.File.Path, current.Chain, pawn, request.SinceSeq, request.ThroughSeq, ConsolidationLimits.MaxEvents, tick, facts, Names: names.Current);
        var language = UpdateLanguage.ActiveLanguage;
        var accepted = client.AddJob<JobResult.Consolidation>(job, result => GameThread.Perform(() =>
        {
            if (!ReferenceEquals(session(), current))
            {
                LogTool.Debug($"Consolidation for pawn {pawn} answered after its game was left; dropped");
                return;
            }
            var scored = ConsolidationLedger.Apply(current, request, result, tick, names.Set(pawn), language);
            detector.Completed(pawn, tick);
            LogTool.Debug($"Consolidation: {facts.Name} ({pawn}) scored {scored} of {request.Count} events through seq {request.ThroughSeq}; memory: {result.Memory}");
            if (Profiles.SagaRules.Candidate(request, result) is { } remarkable) Remarkable?.Invoke(pawn, remarkable);
        }), language);
        if (!accepted) _ = GameThread.Perform(() => detector.Failed(pawn));
        else LogTool.Debug($"Consolidation: {facts.Name} ({pawn}) submitted, {request.Count} events in ({request.SinceSeq}, {request.ThroughSeq}]");
    }
}

// The names of one consolidation, read on the worker that submits it: the people the window's events and the anchors'
// top memories name (with the placeholders of their conversation lines), the placeholders the pawn's rows and score
// reasons hold, and the current names of all those keys, which the job carries for the server's reads. Set builds, on
// the game thread, the names the reply is stored against.
internal sealed record JobNames(IReadOnlyList<Profiles.NamedText> People, IReadOnlyList<Profiles.NamedText> Placeholders, IReadOnlyDictionary<string, string> Current)
{
    public static JobNames Read(LedgerSession session, int pawn, ConsolidationRequest request, long nowTick, bool rebuild)
    {
        var placeholders = Profiles.StoredNameInputs.PawnPlaceholders(session, pawn);
        List<Profiles.NamedText> people =
        [
            .. Profiles.StoredNameInputs.WindowPeople(session, pawn, request.SinceSeq, request.ThroughSeq)
                .Concat(Profiles.StoredNameInputs.AnchorPeople(session, pawn, nowTick, rebuild ? request.SinceSeq : null))
                .Distinct(),
        ];
        return new JobNames(people, placeholders, Profiles.GameNames.Directory.Subset(placeholders.Concat(people).Select(p => p.Key)));
    }

    public Profiles.NameSet Set(int pawn) => Profiles.GameNames.ForJob(pawn, People, Placeholders);
}
