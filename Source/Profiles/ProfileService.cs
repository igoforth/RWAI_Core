using System.Globalization;
using AICore.Ledger;
using RimWorld;
using Verse;

namespace AICore.Profiles;

// The mod's side of profiles. It keeps the backlog of pawns waiting for one, seeded per ledger session from the
// persona rows already written and fed by the first-relevance hooks (ProfilePatches). Tick, from the scheduled task
// table, writes profiles while the server is Online, as many pawns at once as the server answers jobs at once
// (JobClient.MaxConcurrentJobs). Each pawn's chain is strictly ordered, the next job submitted from the previous
// one's answer, and a pawn never has two jobs at once (its chain, its split or its saga entry): the pawn is reflected
// on the game thread, write_origin weaves its life before the colony into one paragraph from the draft, split_origin
// retells the stored paragraph as the Bio tab's childhood and adulthood texts, write_persona invents its manner from
// the stored paragraph, and each answer is stored on the game thread. A pawn whose origin exists already (the player
// wrote one) starts at the split when the row needs one, else at its persona. An origin the player edits, or a row
// left without parts, is queued for the split alone (SplitAgain), which runs before the backlog's next pawn; an edit
// keeps the old parts, marked stale, so the Bio tab shows them until the new split is stored. A step that fails is
// tried again after the ProfileRetries backoff (1, 5, 15 minutes), then given up for the session. SagaFor writes one
// saga entry for an event a consolidation found remarkable.
// The rows (origin, persona, saga, profile_view and the player's notes) are read through a cache kept per session,
// which every write here updates, so the Bio tab and the Profile tab can ask each frame. Names in what the model and
// the player write are stored as placeholders (NameTokens), against the names the job or the edit had (GameNames):
// Origin, Persona and Saga hand out the text rendered with the current names, and every job is sent rendered text.
// The first session of a timeline also runs NameMigrationRunner over the rows stored before placeholders. Every row
// records the language it was written in (the job's, or the active one for the player's edit), and before a job
// embeds a pawn's parts Translations carries any part in another language into the current one (RecordTranslator).
// Game thread only.
public sealed class ProfileService
{
    // A job that has not answered by then is given up, so one lost answer cannot stall the backlog.
    public static readonly TimeSpan FlightLimit = TimeSpan.FromMinutes(10);

    // How many waiting pawns one tick may look up before it gives up for the tick (pawns no longer in the world).
    private const int TakesPerTick = 4;

    // The pawn's events around a saga's moment that the server reads, on either side (profiles.py's SAGA_CONTEXT_*).
    private const int SagaContextBefore = 4;
    private const int SagaContextAfter = 2;

    // What a saga job sends: the stored entries (which the reply's retire indexes), the origin, persona and entries
    // rendered, and the placeholders the stored parts held.
    private sealed record SagaInput(IReadOnlyList<SagaEntry> Stored, string Origin, Persona Persona, IReadOnlyList<SagaEntry> Rendered, IReadOnlyList<NamedText> Placeholders);

    private readonly Func<LedgerSession?> session;
    private readonly Func<bool> online;
    private readonly JobClient client;
    private readonly Dictionary<(string Kind, int Pawn), string?> rows = [];
    private readonly HashSet<int> sagas = [];
    private readonly Dictionary<int, long> waitingSagas = [];
    private readonly List<int> splits = [];
    private readonly Dictionary<int, Flight> flights = [];
    private readonly ProfileRetries retries = new();
    private LedgerSession? seededFor;

    // One pawn's origin, split and persona being written, or its split alone (SplitOnly), which leaves the backlog be.
    private sealed class Flight(LedgerSession session, int pawn, ProfileFacts facts, bool force, ProfileTrigger trigger, bool splitOnly = false)
    {
        public LedgerSession Session { get; } = session;
        public int Pawn { get; } = pawn;
        public ProfileFacts Facts { get; } = facts;
        public bool Force { get; } = force;
        public ProfileTrigger Trigger { get; } = trigger;
        public bool SplitOnly { get; } = splitOnly;
        public DateTime Started { get; } = DateTime.UtcNow;
        public uint? JobId { get; set; }

        // The names the run's jobs had, which their replies are stored against.
        public NameSet Names { get; set; } = NameSet.Empty;
    }

    public ProfileService(Func<LedgerSession?> session, Func<bool> online, JobClient client)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(online);
        ArgumentNullException.ThrowIfNull(client);
        this.session = session;
        this.online = online;
        this.client = client;
        Encounters = new EncounterRecorder(session);
        Translations = new RecordTranslator(this, session, online, client);
    }

    // Carries the pawns' stored parts into the game's language before a job reads them.
    public RecordTranslator Translations { get; }

    // Where and how the player first met each pawn, which the origin job closes with.
    public EncounterRecorder Encounters { get; }

    public ProfileBacklog Backlog { get; } = new();

    public LedgerSession? Session => session();

    // Whether the pawn's origin, split or persona is being written.
    public bool IsWriting(int pawn) => flights.ContainsKey(pawn);

    public int WritingCount => flights.Count;

    // Whether the pawn's failed profile was given up for this session.
    public bool GaveUp(int pawn) => retries.GaveUp(pawn);

    public bool WritingSaga(int pawn) => sagas.Contains(pawn);

    // The pawn ids whose rows of one kind are visible to the session, from the rows' keys.
    public static IEnumerable<int> ProfiledIds(IEnumerable<StateRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return Ids(rows);
    }

    private static IEnumerable<int> Ids(IEnumerable<StateRow> rows)
    {
        foreach (var row in rows)
        {
            if (int.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pawn)) yield return pawn;
        }
    }

    // Whether the pawn is a person to RimWorldAI (ProfileEligibility): every humanlike, flesh or not, unless its race
    // says otherwise through RWAIProfileExtension. The one test the Profile tab, the backlog, sagas, encounter rows and
    // consolidation all ask.
    public static bool Eligible(Pawn pawn) => pawn?.def is { } race && RaceEligible(race);

    public static bool RaceEligible(ThingDef race)
    {
        ArgumentNullException.ThrowIfNull(race);
        return ProfileEligibility.For(race.race?.Humanlike == true, race.GetModExtension<RWAIProfileExtension>()?.profiles);
    }

    // A new session starts everything over: the backlog from the ledger's persona rows (a pawn with a persona is
    // profiled), the split queue from the origin rows that need a split, the read cache, the retries, and whatever was
    // in flight for the old session.
    public void Reseed()
    {
        Encounters.Reseed();
        var current = Session;
        if (ReferenceEquals(current, seededFor)) return;
        seededFor = current;
        Backlog.Clear();
        rows.Clear();
        sagas.Clear();
        waitingSagas.Clear();
        splits.Clear();
        flights.Clear();
        retries.Clear();
        if (current is null) return;
        GameNames.Refresh();
        NameMigrationRunner.Start(current, () => Session, Forget);
        Backlog.Seed(ProfiledIds(current.Query.LatestStates(Profiles.Persona.Kind)));
        foreach (var row in current.Query.LatestStates(PawnOrigin.Kind))
        {
            if (PawnOrigin.FromJson(row.PayloadJson) is { NeedsSplit: true } && int.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pawn))
                splits.Add(pawn);
        }
        LogTool.Debug($"Profiles: backlog seeded, {Backlog.Count} waiting");
    }

    public void Offer(Pawn pawn, ProfileTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (!Eligible(pawn)) return;
        Reseed();
        if (retries.Holds(pawn.thingIDNumber, DateTime.UtcNow)) return;
        if (Backlog.Offer(pawn.thingIDNumber, trigger, Find.TickManager.TicksGame))
            LogTool.Debug($"Profiles: {pawn.LabelShort} ({pawn.thingIDNumber}) waits for a profile ({trigger})");
    }

    public void OfferAll(IEnumerable<Pawn> pawns, ProfileTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        foreach (var pawn in pawns.ToList()) Offer(pawn, trigger);
    }

    // The pawn's parts as they read now, every placeholder filled in with the current name.
    public PawnOrigin? Origin(int pawn) => GameNames.Render(StoredOrigin(pawn));

    public Persona? Persona(int pawn) => GameNames.Render(StoredPersona(pawn));

    public PawnSaga? Saga(int pawn) => GameNames.Render(StoredSaga(pawn));

    // The pawn's card for a job that voices it (PawnCard.Render without the situation, which the caller renders apart):
    // the persona, origin, saga and condensed memory as they read now. Null when the pawn has none of them yet, so the
    // caller writes a thin card from the game's own facts. A conversation cannot wait for a translation, so a part in
    // another language than the current one is left out and the pawn is queued for its translation, which the next
    // card reads. Game thread, like every reader here.
    public string? Card(int pawn, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var stored = StoredRecords(pawn);
        var records = stored.ForPrompt(RecordTranslator.Language);
        if (!stored.InLanguage(RecordTranslator.Language)) Translations.Soon(pawn);
        var persona = GameNames.Render(records.Persona);
        var origin = GameNames.Render(records.Origin);
        var saga = GameNames.Render(records.Saga);
        var memory = records.Memory?.Text;
        if (persona is null && origin is null && (saga is null || saga.Entries.Count == 0) && string.IsNullOrWhiteSpace(memory)) return null;
        return PawnCard.Render(name, persona, origin, saga, memory, names: GameNames.Directory.Resolve, labels: CardLabels.Current);
    }

    // The voice card a conversation shows (PawnCard.Voice): the persona's three words and the origin paragraph, as
    // much of it as the pawn would tell a listener this close (TopicWeights.Closeness), as they read now, in the
    // current language only (a part in another one is left out and the pawn queued for its translation, as Card does).
    // Null when the pawn has neither yet. A group's card holds the origin to maxOrigin characters (GroupRules.OriginChars).
    public string? VoiceCard(int pawn, double closeness, int maxOrigin = ProfileLimits.MaxOrigin)
    {
        var records = PromptRecords(pawn);
        return PawnCard.Voice(records.Persona, records.Origin, closeness, GameNames.Directory.Resolve, CardLabels.Current, maxOrigin);
    }

    // The pawn's parts a prompt may show: those in the current language, every placeholder filled in with the current
    // name (the memory row's text and its language as stored). A part in another language is left out and the pawn is
    // queued for its translation. Game thread.
    public PawnRecords PromptRecords(int pawn)
    {
        var stored = StoredRecords(pawn);
        var records = stored.ForPrompt(RecordTranslator.Language);
        if (!stored.InLanguage(RecordTranslator.Language)) Translations.Soon(pawn);
        return new PawnRecords(GameNames.Render(records.Origin), GameNames.Render(records.Persona), GameNames.Render(records.Saga), records.Memory);
    }

    // The pawn's parts as stored (placeholders and all), with its memory row: what a translation reads and checks.
    public PawnRecords StoredRecords(int pawn) => new(StoredOrigin(pawn), StoredPersona(pawn), StoredSaga(pawn),
        Session?.LatestState(PawnMemoryState.Kind, PawnMemoryState.Key(pawn)) is { } row ? PawnMemoryState.FromJson(row.PayloadJson) : null);

    // A translation's new versions, each stored through the cache; an origin left without parts (or with parts from an
    // earlier text) is queued for its split unless the pawn's chain is writing it now.
    public void StoreTranslated(int pawn, TranslatedRecords translated)
    {
        ArgumentNullException.ThrowIfNull(translated);
        if (translated.Origin is { } origin)
        {
            _ = Store(PawnOrigin.Kind, pawn, origin.ToJson());
            if (origin.NeedsSplit && !flights.ContainsKey(pawn)) _ = SplitAgain(pawn);
        }
        if (translated.Persona is { } persona) _ = Store(Profiles.Persona.Kind, pawn, persona.ToJson());
        if (translated.Saga is { } saga) _ = Store(PawnSaga.Kind, pawn, saga.ToJson());
        if (translated.Memory is { } memory) _ = Session?.SetState(PawnMemoryState.Kind, PawnMemoryState.Key(pawn), memory.ToJson());
    }

    private PawnOrigin? StoredOrigin(int pawn) => Payload(PawnOrigin.Kind, pawn) is { } json ? PawnOrigin.FromJson(json) : null;

    private Persona? StoredPersona(int pawn) => Payload(Profiles.Persona.Kind, pawn) is { } json ? Profiles.Persona.FromJson(json) : null;

    private PawnSaga? StoredSaga(int pawn) => Payload(PawnSaga.Kind, pawn) is { } json ? PawnSaga.FromJson(json) : null;

    // Drops a cached row the migration replaced.
    private void Forget(string kind, int pawn) => rows.Remove((kind, pawn));

    // The names a player's edit of the pawn's parts is stored against: the pawn's, the colony's, its relatives' and the
    // placeholders its stored parts hold (the edit starts from them rendered).
    private NameSet EditNames(int pawn) => GameNames.ForJob(pawn, [],
        StoredNames.Placeholders(StoredNames.Texts(StoredOrigin(pawn)), StoredNames.Texts(StoredPersona(pawn)), StoredNames.Texts(StoredSaga(pawn))));

    public ProfileRow? Notes(int pawn) => Payload(ProfileRow.Kind, pawn) is { } json ? ProfileRow.FromJson(json) : null;

    // Whether the player keeps the game's own backstory text in this pawn's Bio tab.
    public bool ShowsVanilla(int pawn) => Payload(ProfileView.Kind, pawn) is { } json && ProfileView.FromJson(json)?.Vanilla == true;

    public bool SetVanilla(int pawn, bool vanilla) => Store(ProfileView.Kind, pawn, new ProfileView(vanilla).ToJson());

    // The player's writes: each is a new version with the player as its source, cut to the stored caps. An edited
    // origin keeps the parts split from the old text, marked stale, so the Bio tab shows them until the split queued
    // again answers; the edit also clears the pawn's retry count.
    public bool WriteOrigin(int pawn, string text)
    {
        var stored = EditNames(pawn).Tokenize(ProfileText.Clip(text, ProfileLimits.MaxOrigin));
        var language = UpdateLanguage.ActiveLanguage;
        var edited = StoredOrigin(pawn) is { } previous ? previous.Edited(stored, Now, language) : new PawnOrigin(stored, Source: ProfileSource.Player, Tick: Now, Language: language);
        var written = Store(PawnOrigin.Kind, pawn, edited.ToJson());
        if (!written) return false;
        retries.Succeeded(pawn);
        _ = SplitAgain(pawn);
        return true;
    }

    // Queues the pawn's stored origin for the split alone; it runs once the server is Online and the pawn has no
    // other job. False when the pawn has no origin.
    public bool SplitAgain(int pawn)
    {
        if (StoredOrigin(pawn) is not { Text.Length: > 0 }) return false;
        if (!splits.Contains(pawn)) splits.Add(pawn);
        return true;
    }

    // A founder's origin written on the new-game screen (StartingStories), its names already placeholders, stored as
    // the model's row unless the pawn has an origin or a job already; the pawn's chain then starts at its split when
    // the parts never came, else at its persona. False when nothing was stored.
    public bool AdoptOrigin(int pawn, PawnOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (origin.Text.Length == 0 || Busy(pawn) || StoredOrigin(pawn) is not null) return false;
        return Store(PawnOrigin.Kind, pawn, (origin with { Source = ProfileSource.Model }).ToJson());
    }

    public bool SplitPending(int pawn) => splits.Contains(pawn) || flights.TryGetValue(pawn, out var running) && running.SplitOnly;

    public bool WritePersona(int pawn, Persona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);
        var clipped = (persona with { Source = ProfileSource.Player, Tick = Now, Language = UpdateLanguage.ActiveLanguage }).Clipped();
        var written = Store(Profiles.Persona.Kind, pawn, StoredNames.Map(clipped, EditNames(pawn).Tokenize).ToJson());
        if (written && !flights.ContainsKey(pawn)) Backlog.Completed(pawn);
        return written;
    }

    // The saga as the player left it, its entries rendered (SagaRules.Edit and Add over Saga's text).
    public bool WriteSaga(int pawn, PawnSaga? saga) => saga is not null && Store(PawnSaga.Kind, pawn, StoredNames.Map(saga, EditNames(pawn).Tokenize).ToJson());

    public bool WriteNotes(int pawn, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Store(ProfileRow.Kind, pawn, new ProfileRow(text.Trim().Length <= ProfileLimits.MaxNotes ? text.Trim() : text.Trim()[..ProfileLimits.MaxNotes], ProfileSource.Player, Now).ToJson());
    }

    // A new game: the origins written on the new-game screen are stored first (starting), the scenario's own text is
    // kept as the colony's seed for the chronicle's first entry and as the starting colonists' encounter, and they
    // wait for profiles first.
    public void GameStarted(StartingStories? starting = null)
    {
        Reseed();
        if (starting is not null && Session is not null)
            LogTool.Debug($"Profiles: {starting.Persist(this, PawnsFinder.AllMaps_FreeColonists)} origins kept from the new-game screen");
        else starting?.Forget();
        if (Session is { } current)
        {
            var seed = ColonySeedCapture.Capture(Find.TickManager.TicksGame);
            _ = current.SetState(ColonySeed.Kind, ColonySeed.Key, seed.ToJson());
            Encounters.Founders(PawnsFinder.AllMaps_FreeColonists, seed);
            LogTool.Debug($"Profiles: colony seed stored for scenario '{seed.Scenario}' with {seed.Colonists.Count} colonists");
        }
        OfferAll(PawnsFinder.AllMaps_FreeColonists, ProfileTrigger.Joined);
    }

    // The scheduled task: offers the colony's own people (a colonist who joined or was born, a prisoner taken, since
    // the last tick or before this load; the profiled ones cost a set lookup), gives up a job that never answered,
    // releases the retries whose delay has passed, then while the server is Online starts queued splits and waiting
    // pawns until as many pawns are in flight as the server answers jobs at once.
    public void Tick()
    {
        if (Verse.Current.ProgramState != ProgramState.Playing) return;
        Reseed();
        if (Session is not { } current) return;
        var now = DateTime.UtcNow;
        foreach (var running in flights.Values.Where(f => now - f.Started >= FlightLimit).ToList())
        {
            if (running.JobId is { } jobId) client.Cancel(jobId);
            Unanswered(running, $"no answer in {FlightLimit.TotalMinutes:0} minutes");
        }
        foreach (var retry in retries.Due(now)) Release(retry);
        Encounters.Sweep(PawnsFinder.AllMaps_FreeColonists);
        Encounters.Sweep(PawnsFinder.AllMaps_PrisonersOfColony);
        OfferAll(PawnsFinder.AllMaps_FreeColonists, ProfileTrigger.Joined);
        OfferAll(PawnsFinder.AllMaps_PrisonersOfColony, ProfileTrigger.Captured);
        if (!online()) return;
        var limit = client.MaxConcurrentJobs;
        while (flights.Count < limit && BeginSplit(current)) { }
        for (var i = 0; i < TakesPerTick && flights.Count < limit && Backlog.Take() is { } request; i++)
        {
            if (Busy(request.Pawn))
            {
                // its split or saga entry runs first; the request waits for a later tick
                Backlog.Failed(request.Pawn);
                _ = Backlog.Offer(request.Pawn, request.Trigger, request.Tick);
                continue;
            }
            if (PawnLookup.Find(request.Pawn) is { } pawn && Begin(current, pawn, force: false, request.Trigger)) continue;
            Backlog.Failed(request.Pawn);
        }
    }

    // A pawn has a job in flight: its profile chain, its split, its saga entry or the translation of its parts.
    public bool Busy(int pawn) => flights.ContainsKey(pawn) || sagas.Contains(pawn) || Translations.InFlight(pawn);

    // A retry whose delay passed: a split goes back on the split queue, a profile back in the backlog.
    private void Release(ProfileRetry retry)
    {
        LogTool.Message($"Profiles: trying pawn {retry.Pawn}'s {(retry.SplitOnly ? "split" : "profile")} again");
        if (retry.SplitOnly) _ = SplitAgain(retry.Pawn);
        else _ = Backlog.Offer(retry.Pawn, retry.Trigger, Now);
    }

    // Writes the pawn's origin and persona now, out of turn, replacing any it has; false when no game, session or
    // server is there, the pawn has a job in flight, or it cannot be reflected now.
    public bool ProfileNow(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (Verse.Current.ProgramState != ProgramState.Playing || !online()) return false;
        Reseed();
        if (Session is not { } current || Busy(pawn.thingIDNumber)) return false;
        if (!Backlog.Claim(pawn.thingIDNumber)) return false;
        retries.Succeeded(pawn.thingIDNumber);
        if (Begin(current, pawn, force: true, ProfileTrigger.Joined)) return true;
        Backlog.Failed(pawn.thingIDNumber);
        return false;
    }

    // One saga entry for an event the pawn would tell its grandchildren about, from the consolidation that scored it
    // (SagaRules.Candidate) or a developer's request. A pawn without an origin and persona yet is offered first and
    // its entry written once they exist, as is one whose profile chain or split is in flight; one saga job per pawn
    // runs at a time, and an event already in the saga is skipped. Nothing starts while the server is not Online.
    // Returns whether an entry was started or set to wait.
    public bool SagaFor(int pawn, long eventSeq)
    {
        if (Verse.Current.ProgramState != ProgramState.Playing || !online()) return false;
        Reseed();
        if (Session is not { } current || sagas.Contains(pawn)) return false;
        var subject = PawnLookup.Find(pawn);
        // a pawn that gets no profile never gets its origin and persona, so its entry would wait for good
        if (subject is not null && !Eligible(subject)) return false;
        var saga = StoredSaga(pawn);
        if (saga?.Holds(eventSeq) == true) return false;
        var origin = StoredOrigin(pawn);
        var persona = StoredPersona(pawn);
        if (flights.ContainsKey(pawn))
        {
            waitingSagas[pawn] = eventSeq;
            return true;
        }
        if (origin is null || persona is null)
        {
            waitingSagas[pawn] = eventSeq;
            if (subject is not null) Offer(subject, ProfileTrigger.Joined);
            LogTool.Debug($"Profiles: saga entry for pawn {pawn} (event {eventSeq}) waits for its origin and persona");
            return true;
        }
        if (subject is null) return false;
        _ = sagas.Add(pawn);
        var facts = Facts(subject);
        // the origin, persona and entries are read once the pawn's parts are in the current language
        Translations.Then(pawn, translated =>
        {
            if (!ReferenceEquals(Session, current) || Verse.Current.ProgramState != ProgramState.Playing
                || StoredOrigin(pawn) is not { } storedOrigin || StoredPersona(pawn) is not { } storedPersona)
            {
                _ = sagas.Remove(pawn);
                return;
            }
            var storedSaga = StoredSaga(pawn);
            var entries = storedSaga?.Entries ?? [];
            var now = (long)Find.TickManager.TicksGame;
            var sent = new SagaInput(entries, GameNames.Render(storedOrigin.Text), GameNames.Render(storedPersona)!, [.. entries.Select(e => StoredNames.Map(e, GameNames.Render))],
                [.. StoredNames.Placeholders(StoredNames.Texts(storedOrigin), StoredNames.Texts(storedPersona), StoredNames.Texts(storedSaga))]);
            var language = UpdateLanguage.ActiveLanguage;
            _ = Task.Run(() => SubmitSaga(current, pawn, eventSeq, now, facts, sent, language));
        });
        return true;
    }

    // The pawn's facts as the profile jobs state them.
    public static ProfileFacts Facts(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return new ProfileFacts(
            pawn.LabelShort,
            pawn.ageTracker?.AgeBiologicalYears ?? 0,
            pawn.gender == Gender.None ? null : pawn.gender.GetLabel(),
            [.. pawn.story?.traits?.allTraits?.Select(t => t.LabelCap) ?? []],
            pawn.story?.Adulthood is not null,
            BornInColony(pawn));
    }

    // A colony child keeps the game's colony-child childhood until it grows up, and a pawn born to the colony has been
    // a colonist for its whole life (within a day); a vat-grown child, whose body aged faster, counts by the first.
    public static bool BornInColony(Pawn pawn) => Beginning(pawn) == ColonyBeginning.Born;

    // How the pawn came to the colony when it was not met (ColonyBeginnings). Without scope facts (framed, founder)
    // only the pawn's own life decides: born, or made with a body grown beyond its years (an android a creation station
    // starts at age 0 with an adult's life stage). EncounterRecorder passes what it knows of the moment, which also
    // makes a fresh colonist that no incident or quest brought onto a home map a made one.
    public static ColonyBeginning Beginning(Pawn pawn, bool framed = true, bool founder = false)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        var colonist = pawn.records is { } records ? (long)records.GetAsInt(RecordDefOf.TimeAsColonistOrColonyAnimal) : 0;
        var age = pawn.ageTracker;
        return ColonyBeginnings.Of(new BeginningFacts(
            ColonyChildBackstory: pawn.story?.Childhood?.IsPlayerColonyChildBackstory == true,
            WholeLifeColonist: age is not null && colonist > 0 && colonist >= age.AgeBiologicalTicks - GenDate.TicksPerDay,
            Grown: age is not null && pawn.DevelopmentalStage.Adult() && !age.Adult,
            FreeColonist: pawn.IsFreeColonist,
            Founder: founder,
            Framed: framed,
            OnHomeMap: pawn.MapHeld is { IsPlayerHome: true },
            JustJoined: colonist <= GenDate.TicksPerDay));
    }

    private static long Now => Verse.Current.ProgramState == ProgramState.Playing ? Find.TickManager.TicksGame : 0;

    private string? Payload(string kind, int pawn)
    {
        Reseed();
        if (Session is not { } current) return null;
        if (rows.TryGetValue((kind, pawn), out var cached)) return cached;
        var json = current.LatestState(kind, ProfileText.Key(pawn))?.PayloadJson;
        rows[(kind, pawn)] = json;
        return json;
    }

    private bool Store(string kind, int pawn, string json)
    {
        Reseed();
        if (Session is not { } current) return false;
        if (current.SetState(kind, ProfileText.Key(pawn), json) <= 0) return false;
        rows[(kind, pawn)] = json;
        return true;
    }

    private bool Begin(LedgerSession current, Pawn pawn, bool force, ProfileTrigger trigger)
    {
        var id = pawn.thingIDNumber;
        var run = new Flight(current, id, Facts(pawn), force, trigger);
        var stored = StoredOrigin(id);
        run.Names = GameNames.ForJob(id, [], StoredNames.Placeholders(StoredNames.Texts(stored)));
        if (!force && stored is { Text.Length: > 0 } origin)
        {
            flights[id] = run;
            LogTool.Debug($"Profiles: {run.Facts.Name} ({id}) has an origin; {(origin.NeedsSplit ? "splitting it for the Bio tab" : "writing the persona")}");
            Proceed(run, stored => stored.NeedsSplit ? SubmitSplit(run, stored.Text) : SubmitPersona(run, stored.Text));
            return true;
        }
        if (PawnReflection.Reflect(pawn) is not { } clean) return false;
        run.Names = run.Names.With(GameNames.People(clean));
        var draft = PawnDraft.RenderOrigin(PawnDigest.From(clean), DraftLabels.Draft);
        var encounter = EncounterFor(pawn, run.Facts);
        if (encounter is not null) run.Names = run.Names.With(GameNames.Directory.Known(StoredNames.Placeholders(StoredNames.Texts(encounter))));
        var made = !run.Facts.BornInColony && (encounter?.How.Cause == EncounterCause.Created || Beginning(pawn) == ColonyBeginning.Made);
        var language = UpdateLanguage.ActiveLanguage;
        var jobId = client.Submit<JobResult.Origin>(
            new Job.Origin(id, run.Facts, draft, encounter is null ? null : EncounterRecorder.Render(encounter), made),
            result => GameThread.Perform(() => OriginWritten(run, result, language)),
            (outcome, reason) => _ = GameThread.Perform(() => Unanswered(run, $"{outcome}: {reason}")),
            language);
        if (jobId is null) return false;
        flights[id] = run;
        run.JobId = jobId;
        LogTool.Debug($"Profiles: writing {run.Facts.Name}'s ({id}) origin from a {draft.Length}-character draft{(made ? ", made in the colony" : "")}");
        return true;
    }

    // The encounter the origin closes with, written now from the fallback when the game never showed the pawn through
    // the sighting hook; none for a pawn born in the colony, whose origin is its birth.
    private PawnEncounter? EncounterFor(Pawn pawn, ProfileFacts facts)
    {
        if (facts.BornInColony) return null;
        Encounters.Ensure(pawn);
        return Encounters.Read(pawn.thingIDNumber);
    }

    // The first queued split whose pawn has no job in flight and whose pawn and origin are still there, as a flight of
    // its own; a split whose pawn is busy stays queued for a later tick.
    private bool BeginSplit(LedgerSession current)
    {
        for (var i = 0; i < splits.Count; i++)
        {
            var id = splits[i];
            if (Busy(id)) continue;
            splits.RemoveAt(i);
            if (PawnLookup.Find(id) is not { } pawn || StoredOrigin(id) is not { Text.Length: > 0 } origin)
            {
                i--;
                continue;
            }
            var run = new Flight(current, id, Facts(pawn), force: false, ProfileTrigger.Joined, splitOnly: true)
            {
                Names = GameNames.ForJob(id, [], StoredNames.Placeholders(StoredNames.Texts(origin))),
            };
            flights[id] = run;
            LogTool.Debug($"Profiles: splitting {run.Facts.Name}'s ({id}) origin again for the Bio tab");
            Proceed(run, stored => SubmitSplit(run, stored.Text));
            return true;
        }
        return false;
    }

    // The flight's next step, once the pawn's parts are in the current language (Translations; a failed translation
    // lets the step go anyway): submit is handed the stored origin as it then stands. A pawn whose origin is gone, or
    // a job the client refuses (its backlog is full), fails the step.
    private void Proceed(Flight run, Func<PawnOrigin, bool> submit) => Translations.Then(run.Pawn, _ =>
    {
        if (!IsLive(run)) return;
        if (StoredOrigin(run.Pawn) is not { Text.Length: > 0 } stored) Unanswered(run, "the origin is gone");
        else if (!submit(stored)) Unanswered(run, "the job queue is full");
    });

    // Each Submit leaves the flight to its caller when the client refuses the job. Origin is the stored paragraph; the
    // job is sent it rendered, and its answer is stored in the job's language.
    private bool SubmitSplit(Flight run, string origin)
    {
        var language = UpdateLanguage.ActiveLanguage;
        var jobId = client.Submit<JobResult.OriginSplit>(
            new Job.OriginSplit(run.Pawn, run.Facts, GameNames.Render(origin)),
            result => GameThread.Perform(() => SplitWritten(run, origin, result, language)),
            (outcome, reason) => _ = GameThread.Perform(() => Unanswered(run, $"{outcome}: {reason}")),
            language);
        if (jobId is null) return false;
        run.JobId = jobId;
        return true;
    }

    private bool SubmitPersona(Flight run, string origin)
    {
        var language = UpdateLanguage.ActiveLanguage;
        var jobId = client.Submit<JobResult.Persona>(
            new Job.Persona(run.Pawn, run.Facts, GameNames.Render(origin)),
            result => GameThread.Perform(() => PersonaWritten(run, result, language)),
            (outcome, reason) => _ = GameThread.Perform(() => Unanswered(run, $"{outcome}: {reason}")),
            language);
        if (jobId is null) return false;
        run.JobId = jobId;
        return true;
    }

    private bool IsCurrent(Flight run) => flights.TryGetValue(run.Pawn, out var current) && ReferenceEquals(current, run);

    private bool IsLive(Flight run) => IsCurrent(run) && ReferenceEquals(Session, run.Session);

    private void OriginWritten(Flight run, JobResult.Origin result, SupportedLanguage language)
    {
        if (!IsLive(run)) return;
        var origin = new PawnOrigin(result.Text, Source: ProfileSource.Model, Tick: Now, Language: language).Clipped();
        if (origin.Text.Length == 0)
        {
            Unanswered(run, "the origin came back empty");
            return;
        }
        origin = StoredNames.Map(origin, run.Names.Tokenize);
        _ = Store(PawnOrigin.Kind, run.Pawn, origin.ToJson());
        LogTool.Debug($"Profiles: {run.Facts.Name}'s ({run.Pawn}) origin written, {origin.Text.Length} characters");
        Proceed(run, stored => SubmitSplit(run, stored.Text));
    }

    // The parts join the stored origin they were split from, in the split job's language; when the origin changed
    // meanwhile, the answer is dropped, the stored text queued for its own split, and the run goes on with it.
    private void SplitWritten(Flight run, string split, JobResult.OriginSplit result, SupportedLanguage language)
    {
        if (!IsLive(run)) return;
        if (StoredOrigin(run.Pawn) is not { Text.Length: > 0 } stored)
        {
            Unanswered(run, "the origin is gone");
            return;
        }
        if (string.Equals(stored.Text, split, StringComparison.Ordinal))
        {
            var parts = stored with
            {
                Childhood = Part(run, result.Childhood),
                Adulthood = run.Facts.Adult ? Part(run, result.Adulthood) : null,
                PartsStale = false,
                PartsLanguage = language,
                Openness = result.Openness is { } openness ? new(openness) : null,
            };
            if (!parts.HasParts)
            {
                Unanswered(run, "the split came back empty");
                return;
            }
            _ = Store(PawnOrigin.Kind, run.Pawn, parts.ToJson());
            LogTool.Debug($"Profiles: {run.Facts.Name}'s ({run.Pawn}) origin split for the Bio tab");
        }
        else if (stored.NeedsSplit) _ = SplitAgain(run.Pawn);
        if (run.SplitOnly || (!run.Force && StoredPersona(run.Pawn) is not null))
        {
            End(run, completed: true);
            return;
        }
        Proceed(run, current => SubmitPersona(run, current.Text));
    }

    private void PersonaWritten(Flight run, JobResult.Persona result, SupportedLanguage language)
    {
        if (!IsLive(run)) return;
        var persona = (result.Value with { Source = ProfileSource.Model, Tick = Now, Language = language }).Clipped();
        _ = Store(Profiles.Persona.Kind, run.Pawn, StoredNames.Map(persona, run.Names.Tokenize).ToJson());
        LogTool.Debug($"Profiles: {run.Facts.Name}'s ({run.Pawn}) persona written: {persona.Temperament}, {persona.Speech}, {persona.Outlook}");
        End(run, completed: true);
    }

    // One of the Bio tab's texts as stored: cut to its cap, then its names replaced; null when empty.
    private static string? Part(Flight run, string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : run.Names.Tokenize(ProfileText.Clip(text, ProfileLimits.MaxOriginPart));

    // A step that failed ends the pawn's flight and schedules the retry (ProfileRetries), or gives the pawn up for
    // the session once the delays are spent.
    private void Unanswered(Flight run, string reason)
    {
        if (!IsCurrent(run)) return;
        var delay = retries.Failed(new ProfileRetry(run.Pawn, run.Trigger, run.SplitOnly), DateTime.UtcNow);
        var what = run.SplitOnly ? "origin split" : "profile";
        LogTool.Warning(delay is { } wait
            ? $"Profiles: {run.Facts.Name}'s ({run.Pawn}) {what} was not written, {reason}; trying again in {wait.TotalMinutes:0} minutes"
            : $"Profiles: {run.Facts.Name}'s ({run.Pawn}) {what} was not written, {reason}; given up for this session after {ProfileRetries.Delays.Count} retries");
        End(run, completed: false);
    }

    private void End(Flight run, bool completed)
    {
        if (!IsCurrent(run)) return;
        _ = flights.Remove(run.Pawn);
        if (completed) retries.Succeeded(run.Pawn);
        if (!run.SplitOnly)
        {
            if (completed) Backlog.Completed(run.Pawn);
            else Backlog.Failed(run.Pawn);
        }
        if (waitingSagas.Remove(run.Pawn, out var eventSeq)) _ = SagaFor(run.Pawn, eventSeq);
    }

    // Worker: the server reads the event from the file, so the writer is flushed first; the event's tick dates the
    // entry, which keeps the saga in the order things happened.
    // The entries are sent rendered, with the score reason and the conversation lines the server reads given their
    // current names; the reply is stored against the pawn's names, the people around the event and the placeholders
    // of what was sent.
    private void SubmitSaga(LedgerSession current, int pawn, long eventSeq, long now, ProfileFacts facts, SagaInput input, SupportedLanguage language)
    {
        long tick;
        IReadOnlyList<NamedText> people;
        IReadOnlyList<NamedText> placeholders;
        try
        {
            if (!current.FlushAsync().Wait(TimeSpan.FromSeconds(5)))
                LogTool.Warning("Ledger writer is behind; the saga entry may not find its event");
            var found = current.Query.EventsBySeq([eventSeq]);
            tick = found.Count > 0 ? found[0].Tick : now;
            people = StoredNameInputs.PeopleAround(current, pawn, eventSeq, SagaContextBefore, SagaContextAfter);
            placeholders = [.. input.Placeholders, .. NameTokens.Placeholders(current.Query.LatestSalience(pawn, eventSeq)?.Reason)];
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: the saga entry for pawn {pawn} could not read the ledger: {ex.Message}");
            _ = GameThread.Perform(() => sagas.Remove(pawn));
            return;
        }
        var names = GameNames.Directory.Subset(placeholders.Concat(people).Select(p => p.Key));
        var job = new Job.Saga(current.File.Path, current.Chain, pawn, eventSeq, now, facts, input.Origin, input.Persona, input.Rendered, SagaLimits.MaxEntries, names);
        var jobId = client.Submit<JobResult.Saga>(
            job,
            result => GameThread.Perform(() => SagaWritten(current, pawn, input.Stored, new SagaEntry(tick, result.Text, eventSeq, language), result.Retire, GameNames.ForJob(pawn, people, placeholders))),
            (outcome, reason) => _ = GameThread.Perform(() =>
            {
                _ = sagas.Remove(pawn);
                LogTool.Warning($"Profiles: the saga entry for {facts.Name} ({pawn}) was not written, {outcome}: {reason}");
            }),
            language);
        if (jobId is null) _ = GameThread.Perform(() => sagas.Remove(pawn));
        else LogTool.Debug($"Profiles: writing a saga entry for {facts.Name} ({pawn}) from event {eventSeq}, {input.Stored.Count} entries so far");
    }

    private void SagaWritten(LedgerSession current, int pawn, IReadOnlyList<SagaEntry> sent, SagaEntry candidate, int? retire, NameSet names)
    {
        _ = sagas.Remove(pawn);
        if (!ReferenceEquals(Session, current)) return;
        var merged = SagaRules.Merge(StoredSaga(pawn), sent, candidate, retire, Now, store: names.Tokenize);
        if (merged is null)
        {
            LogTool.Debug($"Profiles: the saga entry for pawn {pawn} was not kept (retire {retire?.ToString(CultureInfo.InvariantCulture) ?? "none"} of {sent.Count})");
            return;
        }
        _ = Store(PawnSaga.Kind, pawn, merged.ToJson());
        LogTool.Debug($"Profiles: saga of pawn {pawn} now holds {merged.Entries.Count} entries");
    }
}

// Finds a pawn by its thingIDNumber among every pawn the game holds, alive or dead. Game thread.
public static class PawnLookup
{
    public static Pawn? Find(int id)
    {
        foreach (var pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
        {
            if (pawn.thingIDNumber == id) return pawn;
        }
        return null;
    }
}

// Reads what a new game says about itself, once, from the scenario, the storyteller, the player faction, the home
// map and the starting roster. Game thread, after Game.FinalizeInit on a game started from the scenario entry.
public static class ColonySeedCapture
{
    public static ColonySeed Capture(long tick)
    {
        var scenario = Find.Scenario;
        var map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
        var storyteller = Find.Storyteller;
        var dialog = scenario?.AllParts.OfType<ScenPart_GameStartDialog>().FirstOrDefault();
        var opening = dialog is null ? null : dialog.text.NullOrEmpty() ? dialog.textKey?.TranslateSimple() : dialog.text;
        return new ColonySeed(
            scenario?.name ?? "",
            scenario?.summary ?? "",
            scenario?.description ?? "",
            scenario?.GetFullInformationText() ?? "",
            opening,
            storyteller?.def?.label ?? "",
            storyteller?.difficultyDef?.label ?? "",
            Faction.OfPlayer.Name,
            Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction?.IsPlayer == true)?.Name,
            map?.Biome?.label ?? "",
            map is null ? "" : GenLocalDate.Season(map).Label(),
            [.. PawnsFinder.AllMaps_FreeColonists.Select(p => p.Name?.ToStringFull ?? p.LabelCap)],
            tick);
    }
}
