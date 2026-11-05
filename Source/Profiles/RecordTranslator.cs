using System.Globalization;
using AICore.Conversations;
using AICore.Ledger;
using RimWorld;
using Verse;

namespace AICore.Profiles;

// Carries pawns' stored texts into the game's language. Every prompt is written in the game's language and names
// none, so a stored text in another language (TextLanguage) never reaches one: before a job embeds a pawn's parts,
// Then translates whatever of them is in another language and runs the job from the answer (a failed translation
// lets the job go anyway, so nothing waits forever). A run covers one pawn: its origin and Bio parts, persona, saga
// and memory row with the score reasons the prompts read (PawnTranslation.Plan), and what it knows of others (its
// acquaintance rows, AcquaintanceTranslation), in batches sent one after another,
// each answer stored on the game thread as new row versions (Source and Tick unchanged) while the stored text is
// still the one that was sent. One run per pawn at a time; a job that asks while one runs waits for it.
// Beside the jobs, the Bio tab and the Profile tab Notice the pawns they draw, and Tick runs a quiet pass after a
// language change or on a game whose rows disagree with the language: colonists and prisoners first, then everyone
// else the game still holds, one pawn at a time and only while the job client is idle, so conversations,
// consolidations and profiles keep their slots. A pawn whose translation fails waits out a backoff before the pass or
// the tabs try it again. Game thread.
public sealed class RecordTranslator
{
    public static readonly TimeSpan FlightLimit = TimeSpan.FromMinutes(10);
    public static IReadOnlyList<TimeSpan> Delays { get; } = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private readonly ProfileService profiles;
    private readonly Func<LedgerSession?> session;
    private readonly Func<bool> online;
    private readonly JobClient client;
    private readonly Dictionary<int, Run> runs = [];
    private readonly List<int> waiting = [];
    private readonly HashSet<int> noticed = [];
    // pawns whose acquaintance rows hold a text in another language, as a conversation found them; cleared by a run
    private readonly HashSet<int> stale = [];
    private readonly Dictionary<int, (int Failures, DateTime Until)> held = [];
    private LedgerSession? seededFor;
    private SupportedLanguage? scannedFor;
    private bool scanning;

    private sealed class Run(LedgerSession session, int pawn, string name, SupportedLanguage language, bool background)
    {
        public LedgerSession Session { get; } = session;
        public int Pawn { get; } = pawn;
        public string Name { get; } = name;
        public SupportedLanguage Language { get; } = language;
        public bool Background { get; } = background;
        public DateTime Started { get; } = DateTime.UtcNow;
        public List<Action<bool>> Then { get; } = [];
        public IReadOnlyList<IReadOnlyList<TranslationText>> Batches { get; set; } = [];
        public int Done { get; set; }
        public IReadOnlyList<NamedText> Placeholders { get; set; } = [];
        public NameSet Names { get; set; } = NameSet.Empty;
        public IReadOnlyDictionary<string, string> Gone { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, string> Current { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        // the other pawns of the pawn's acquaintance rows the run sends texts of
        public IReadOnlyList<int> Others { get; set; } = [];
        public uint? JobId { get; set; }
    }

    public RecordTranslator(ProfileService profiles, Func<LedgerSession?> session, Func<bool> online, JobClient client)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(online);
        ArgumentNullException.ThrowIfNull(client);
        this.profiles = profiles;
        this.session = session;
        this.online = online;
        this.client = client;
    }

    // Whether a pawn has other work that a quiet translation must not cut across (a consolidation in flight); the
    // profile service's own jobs are checked besides.
    public Func<int, bool>? OtherWork { get; set; }

    public static SupportedLanguage Language => UpdateLanguage.ActiveLanguage;

    public bool InFlight(int pawn) => runs.ContainsKey(pawn);

    public int Waiting => waiting.Count;

    public int Running => runs.Count;

    // Whether every part of the pawn the prompts read is in the current language.
    public bool Matches(int pawn) => !stale.Contains(pawn) && profiles.StoredRecords(pawn).InLanguage(Language);

    // Runs next once the pawn's parts are in the current language: at once when they are (or no runtime or session is
    // there to translate them), else after the translation, with whether it succeeded. A pawn whose translation
    // failed lately goes on untranslated until its backoff passes.
    public void Then(int pawn, Action<bool> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (runs.TryGetValue(pawn, out var running))
        {
            running.Then.Add(next);
            return;
        }
        if (session() is not { } current || !online() || Matches(pawn))
        {
            next(true);
            return;
        }
        if (Holds(pawn))
        {
            LogTool.Debug($"Translations: pawn {pawn}'s records are in another language and its translation is held after a failure; the job goes as it is");
            next(false);
            return;
        }
        if (!Start(current, pawn, background: false, next)) next(false);
    }

    // A tab drew the pawn's parts: the first time this session (or since the language or the parts changed) a pawn
    // with a part in another language is queued ahead of the quiet pass.
    public void Notice(int pawn)
    {
        if (!noticed.Add(pawn) || runs.ContainsKey(pawn)) return;
        if (!Matches(pawn)) Soon(pawn);
    }

    // A conversation left out what the pawn knows of another for its language: the pawn's rows go with its next run,
    // queued ahead of the quiet pass.
    public void Stale(int pawn)
    {
        if (stale.Add(pawn)) Soon(pawn);
    }

    // Queues the pawn ahead of the quiet pass (a conversation card left a part out for its language).
    public void Soon(int pawn)
    {
        _ = waiting.Remove(pawn);
        waiting.Insert(0, pawn);
    }

    // Translates the pawn's records now, whatever the backoff says; false when nothing needs it or no session, runtime
    // or name is there.
    public bool Now(int pawn)
    {
        if (runs.ContainsKey(pawn) || session() is not { } current || !online() || Matches(pawn)) return false;
        _ = held.Remove(pawn);
        return Start(current, pawn, background: false, null);
    }

    // The scheduled task: a new session or a new language starts the quiet pass over, a run that never answered is
    // given up, and while the runtime is Online and the job client idle the next waiting pawn starts.
    public void Tick()
    {
        if (Verse.Current.ProgramState != ProgramState.Playing) return;
        var current = session();
        if (!ReferenceEquals(current, seededFor)) Reseed(current);
        if (current is null) return;
        var now = DateTime.UtcNow;
        foreach (var run in runs.Values.Where(r => now - r.Started >= FlightLimit).ToList())
        {
            if (run.JobId is { } jobId) client.Cancel(jobId);
            Finish(run, $"no answer in {FlightLimit.TotalMinutes:0} minutes");
        }
        if (scannedFor != Language && !scanning) Scan(current, Language);
        if (!online() || runs.Values.Any(r => r.Background) || !Idle()) return;
        for (var i = 0; i < waiting.Count; i++)
        {
            var pawn = waiting[i];
            if (Busy(pawn) || Holds(pawn)) continue;
            waiting.RemoveAt(i);
            if (!Matches(pawn)) _ = Start(current, pawn, background: true, null);
            return;
        }
    }

    // How many rows and pawns hold a text in another language now, read from the ledger (the dev action's status).
    public (int Rows, int Pawns) Census()
    {
        if (session() is not { } current) return (0, 0);
        var rows = 0;
        var pawns = 0;
        foreach (var records in ReadAll(current).Values)
        {
            var mismatched = records.Mismatched(Language);
            rows += mismatched;
            if (mismatched > 0) pawns++;
        }
        return (rows, pawns);
    }

    // The job client has nothing queued or in flight: a quiet translation then takes no slot another job wanted.
    private bool Idle()
    {
        var board = client.Monitor.Board;
        return board.Queued.Count == 0 && board.InFlight.Count == 0;
    }

    private bool Busy(int pawn) => runs.ContainsKey(pawn) || profiles.Busy(pawn) || OtherWork?.Invoke(pawn) == true;

    private bool Holds(int pawn) => held.TryGetValue(pawn, out var hold) && (hold.Until > DateTime.UtcNow || hold.Failures > Delays.Count);

    private void Reseed(LedgerSession? current)
    {
        seededFor = current;
        foreach (var run in runs.Values.ToList())
        {
            if (run.JobId is { } jobId) client.Cancel(jobId);
            Finish(run, "its game was left", quiet: true);
        }
        waiting.Clear();
        noticed.Clear();
        stale.Clear();
        held.Clear();
        scannedFor = null;
    }

    // Worker: every pawn's parts read once; the game thread then queues those in another language, the colony's own
    // people first, then everyone else the game still holds.
    private void Scan(LedgerSession current, SupportedLanguage language)
    {
        scanning = true;
        noticed.Clear();
        _ = Task.Run(() =>
        {
            List<int> found;
            try
            {
                found = [.. ReadAll(current).Where(p => p.Value.Mismatched(language) > 0).Select(p => p.Key)];
                found.AddRange(Acquaintances(current).Where(r => r.Value.Mismatched(language)).Select(r => r.Key.Holder).Distinct().Where(h => !found.Contains(h)));
            }
            catch (Exception ex)
            {
                LogTool.Warning($"Translations: the ledger could not be read for the language pass: {ex.Message}");
                found = [];
            }
            return GameThread.Perform(() =>
            {
                scanning = false;
                if (!ReferenceEquals(seededFor, current)) return;
                scannedFor = language;
                var mismatched = found.ToHashSet();
                // a holder whose only texts in another language are what it knows of others
                stale.UnionWith(found);
                var colony = PawnsFinder.AllMaps_FreeColonists.Concat(PawnsFinder.AllMaps_PrisonersOfColony).Select(p => p.thingIDNumber).Where(mismatched.Contains).ToList();
                var others = found.Where(p => !colony.Contains(p) && PawnLookup.Find(p) is not null);
                waiting.RemoveAll(mismatched.Contains);
                waiting.AddRange(colony.Concat(others));
                if (waiting.Count > 0) LogTool.Message($"Translations: {waiting.Count} pawns hold texts in another language than {language}; translating them quietly, {colony.Count} of the colony first");
            });
        });
    }

    // Every acquaintance row along the chain, by its holder and the other pawn.
    private static Dictionary<(int Holder, int Other), Acquaintance> Acquaintances(LedgerSession current)
    {
        var rows = new Dictionary<(int, int), Acquaintance>();
        foreach (var row in current.Query.LatestStates(Acquaintance.Kind))
        {
            if (Acquaintance.TryKey(row.Key, out var holder, out var other) && Acquaintance.FromJson(row.PayloadJson) is { } known) rows[(holder, other)] = known;
        }
        return rows;
    }

    private static Dictionary<int, PawnRecords> ReadAll(LedgerSession current)
    {
        var all = new Dictionary<int, PawnRecords>();
        PawnRecords For(StateRow row, out int pawn)
        {
            if (!int.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out pawn)) return new(null, null, null, null);
            return all.TryGetValue(pawn, out var known) ? known : new(null, null, null, null);
        }
        foreach (var row in current.Query.LatestStates(PawnOrigin.Kind))
        {
            var records = For(row, out var pawn);
            all[pawn] = records with { Origin = PawnOrigin.FromJson(row.PayloadJson) };
        }
        foreach (var row in current.Query.LatestStates(Persona.Kind))
        {
            var records = For(row, out var pawn);
            all[pawn] = records with { Persona = Persona.FromJson(row.PayloadJson) };
        }
        foreach (var row in current.Query.LatestStates(PawnSaga.Kind))
        {
            var records = For(row, out var pawn);
            all[pawn] = records with { Saga = PawnSaga.FromJson(row.PayloadJson) };
        }
        foreach (var row in current.Query.LatestStates(PawnMemoryState.Kind))
        {
            var records = For(row, out var pawn);
            all[pawn] = records with { Memory = PawnMemoryState.FromJson(row.PayloadJson) };
        }
        return all;
    }

    private bool Start(LedgerSession current, int pawn, bool background, Action<bool>? next)
    {
        var name = PawnLookup.Find(pawn)?.LabelShort ?? GameNames.Directory.Resolve(NameKeys.Pawn(pawn));
        if (string.IsNullOrWhiteSpace(name)) return false;
        var records = profiles.StoredRecords(pawn);
        var run = new Run(current, pawn, name, Language, background);
        if (next is not null) run.Then.Add(next);
        var placeholders = StoredNames.Placeholders(StoredNames.Texts(records.Origin), StoredNames.Texts(records.Persona), StoredNames.Texts(records.Saga),
            [records.Memory?.Text]).ToList();
        run.Placeholders = placeholders;
        run.Names = GameNames.ForJob(pawn, [], placeholders);
        runs[pawn] = run;
        var nowTick = (long)Find.TickManager.TicksGame;
        _ = Task.Run(() => Plan(run, records, nowTick));
        return true;
    }

    // Worker: the score reasons the prompts read go with the memory row, so they are read here, then the batches.
    // A placeholder of a pawn the game discarded that history recorded as unnamed goes as its stored label, a word to
    // translate (Gone): nothing can rename that pawn, so the translated text keeps the word in the new language.
    private void Plan(Run run, PawnRecords records, long nowTick)
    {
        IReadOnlyList<IReadOnlyList<TranslationText>> batches;
        IReadOnlyList<NamedText> placeholders;
        IReadOnlyDictionary<string, string> gone;
        IReadOnlyDictionary<string, string> current;
        IReadOnlyList<int> others;
        try
        {
            var reasons = records.Memory is { } memory && PawnRecords.MemoryDiffers(memory, run.Language)
                ? run.Session.Query.TopMemories(run.Pawn, PawnTranslation.Reasons, nowTick).Select(m => m.Salience).ToList()
                : [];
            var known = Acquaintances(run.Session).Where(r => r.Key.Holder == run.Pawn).ToDictionary(r => r.Key.Other, r => r.Value);
            var acquaintances = AcquaintanceTranslation.Groups(known, run.Language);
            batches = [.. PawnTranslation.Plan(records, reasons, run.Language), .. PawnTranslation.Pack(acquaintances)];
            others = [.. known.Keys];
            placeholders = [.. batches.SelectMany(b => b).SelectMany(t => NameTokens.Placeholders(t.Text))];
            var directory = GameNames.Directory;
            var unresolved = directory.Unresolved(placeholders);
            gone = directory.Gone(placeholders, unresolved.Count == 0 ? unresolved : StoredNameInputs.Unnamed(run.Session, run.Pawn, unresolved));
            current = directory.Subset(placeholders.Select(p => p.Key).Where(key => !gone.ContainsKey(key)));
        }
        catch (Exception ex)
        {
            _ = GameThread.Perform(() => Finish(run, $"the ledger could not be read: {ex.Message}"));
            return;
        }
        _ = GameThread.Perform(() =>
        {
            if (!IsCurrent(run)) return;
            run.Batches = batches;
            run.Others = others;
            run.Current = current;
            run.Gone = gone;
            // the reasons' placeholders too, which the records read on the game thread did not hold; a gone label is no name
            run.Names = GameNames.ForJob(run.Pawn, [], run.Placeholders.Concat(placeholders).Where(p => !gone.ContainsKey(p.Key)));
            LogTool.Debug($"Translations: {run.Name} ({run.Pawn}) into {run.Language}, {batches.Sum(b => b.Count)} texts in {batches.Count} requests");
            Next(run);
        });
    }

    private bool IsCurrent(Run run) => runs.TryGetValue(run.Pawn, out var known) && ReferenceEquals(known, run);

    private void Next(Run run)
    {
        if (!IsCurrent(run)) return;
        if (run.Done >= run.Batches.Count)
        {
            Finish(run, null);
            return;
        }
        var batch = run.Batches[run.Done];
        // a placeholder made of an unnamed pawn's label goes as the label in the game's language now (or as stored, for a
        // pawn the game discarded), a word to translate
        var labels = GameNames.Directory.WithLabels(run.Gone);
        IReadOnlyList<TranslationText> sent = [.. batch.Select(text => text with { Text = labels.RenderLabels(text.Text) })];
        var jobId = client.Submit<JobResult.Translation>(
            new Job.Translation(run.Pawn, run.Name, sent, run.Current),
            result => GameThread.Perform(() => Answered(run, batch, result)),
            (outcome, reason) => _ = GameThread.Perform(() => Finish(run, $"{outcome}: {reason}")),
            run.Language);
        if (jobId is null) Finish(run, "the job queue is full");
        else run.JobId = jobId;
    }

    private void Answered(Run run, IReadOnlyList<TranslationText> batch, JobResult.Translation result)
    {
        if (!IsCurrent(run)) return;
        run.JobId = null;
        if (!ReferenceEquals(session(), run.Session))
        {
            Finish(run, "its game was left");
            return;
        }
        var translated = PawnTranslation.Apply(profiles.StoredRecords(run.Pawn), batch, result.Texts, run.Language, run.Names.Tokenize);
        profiles.StoreTranslated(run.Pawn, translated);
        foreach (var reason in translated.Reasons)
        {
            if (run.Session.Query.LatestSalience(run.Pawn, reason.EventSeq) is { } row && string.Equals(row.Reason, reason.Sent, StringComparison.Ordinal))
                _ = run.Session.SetSalience(run.Pawn, reason.EventSeq, row.Score, row.Decay, reason.Text, row.Openness);
        }
        if (batch.Any(t => t.Key.StartsWith(AcquaintanceTranslation.Prefix, StringComparison.Ordinal)))
        {
            // against the rows as stored now: a conversation since may have written a new version
            var rows = new Dictionary<int, Acquaintance>();
            foreach (var other in run.Others)
            {
                if (run.Session.LatestState(Acquaintance.Kind, Acquaintance.Key(run.Pawn, other)) is { } row && Acquaintance.FromJson(row.PayloadJson) is { } known) rows[other] = known;
            }
            foreach (var (other, row) in AcquaintanceTranslation.Apply(rows, batch, result.Texts, run.Language, run.Names.Tokenize))
                _ = run.Session.SetState(Acquaintance.Kind, Acquaintance.Key(run.Pawn, other), row.ToJson());
        }
        run.Done++;
        Next(run);
    }

    // Ends a run: done when failure is null. The jobs that waited on it go either way, except that a run done in a
    // language the game has since left starts over in the new one for them. Quiet ends one whose game was left, which
    // holds nothing back.
    private void Finish(Run run, string? failure, bool quiet = false)
    {
        if (!IsCurrent(run)) return;
        _ = runs.Remove(run.Pawn);
        _ = noticed.Remove(run.Pawn);
        if (quiet)
        {
            LogTool.Debug($"Translations: {run.Name} ({run.Pawn}) stopped, {failure}");
        }
        else if (failure is null)
        {
            _ = held.Remove(run.Pawn);
            _ = stale.Remove(run.Pawn);
            LogTool.Debug($"Translations: {run.Name} ({run.Pawn}) is in {run.Language}");
            if (run.Language != Language && run.Then.Count > 0 && session() is { } current && online())
            {
                var waiters = run.Then.ToList();
                if (Start(current, run.Pawn, background: false, ok => waiters.ForEach(next => next(ok)))) return;
            }
        }
        else
        {
            var failures = (held.TryGetValue(run.Pawn, out var hold) ? hold.Failures : 0) + 1;
            var delay = failures <= Delays.Count ? Delays[failures - 1] : TimeSpan.Zero;
            held[run.Pawn] = (failures, DateTime.UtcNow + delay);
            LogTool.Warning(failures <= Delays.Count
                ? $"Translations: {run.Name}'s ({run.Pawn}) records were not translated into {run.Language}, {failure}; trying again in {delay.TotalMinutes:0} minutes, and any job that needs them goes untranslated meanwhile"
                : $"Translations: {run.Name}'s ({run.Pawn}) records were not translated into {run.Language}, {failure}; given up for this session");
        }
        foreach (var next in run.Then)
        {
            try
            {
                next(failure is null);
            }
            catch (Exception ex)
            {
                LogTool.Error($"Translations: the job waiting on {run.Name}'s ({run.Pawn}) translation failed to start: {ex}");
            }
        }
    }
}
