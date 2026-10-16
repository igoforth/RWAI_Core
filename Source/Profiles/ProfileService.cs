using System.Globalization;
using AICore.Ledger;
using RimWorld;
using Verse;

namespace AICore.Profiles;

// The mod's side of profiles. It keeps the backlog of pawns waiting for one, seeded per ledger session from the
// persona rows already written and fed by the first-relevance hooks (ProfilePatches). Tick, from the scheduled task
// table, writes one pawn's profile at a time while the server is Online: the pawn is reflected on the game thread,
// write_origin retells its life before the colony from the draft, write_persona invents its manner from that origin,
// and each answer is stored on the game thread as its own row. A pawn whose origin exists already (the player wrote
// one) goes straight to its persona. SagaFor writes one saga entry for an event a consolidation found remarkable.
// The rows (origin, persona, saga, profile_view and the player's notes) are read through a cache kept per session,
// which every write here updates, so the Bio tab and the Profile tab can ask each frame. Game thread only.
public sealed class ProfileService
{
    // A job that has not answered by then is given up, so one lost answer cannot stall the backlog.
    public static readonly TimeSpan FlightLimit = TimeSpan.FromMinutes(10);

    // How many waiting pawns one tick may look up before it gives up for the tick (pawns no longer in the world).
    private const int TakesPerTick = 4;

    private readonly Func<LedgerSession?> session;
    private readonly Func<bool> online;
    private readonly JobClient client;
    private readonly Dictionary<(string Kind, int Pawn), string?> rows = [];
    private readonly HashSet<int> sagas = [];
    private readonly Dictionary<int, long> waitingSagas = [];
    private LedgerSession? seededFor;
    private Flight? flight;

    // One pawn's origin and persona being written.
    private sealed class Flight(LedgerSession session, int pawn, ProfileFacts facts, bool force)
    {
        public LedgerSession Session { get; } = session;
        public int Pawn { get; } = pawn;
        public ProfileFacts Facts { get; } = facts;
        public bool Force { get; } = force;
        public DateTime Started { get; } = DateTime.UtcNow;
        public uint? JobId { get; set; }
    }

    public ProfileService(Func<LedgerSession?> session, Func<bool> online, JobClient client)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(online);
        ArgumentNullException.ThrowIfNull(client);
        this.session = session;
        this.online = online;
        this.client = client;
    }

    public ProfileBacklog Backlog { get; } = new();

    public LedgerSession? Session => session();

    // The pawn whose profile is being written, if any.
    public int? Writing => flight?.Pawn;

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

    // Only humanlike flesh pawns outside the colony are profiled from the arrival hooks; colonists come in through Joined.
    public static bool Eligible(Pawn pawn) => pawn is { RaceProps: { Humanlike: true, IsFlesh: true } };

    // A new session starts everything over: the backlog from the ledger's persona rows (a pawn with a persona is
    // profiled), the read cache, and whatever was in flight for the old session.
    public void Reseed()
    {
        var current = Session;
        if (ReferenceEquals(current, seededFor)) return;
        seededFor = current;
        Backlog.Clear();
        rows.Clear();
        sagas.Clear();
        waitingSagas.Clear();
        flight = null;
        if (current is null) return;
        Backlog.Seed(ProfiledIds(current.Query.LatestStates(Profiles.Persona.Kind)));
        LogTool.Debug($"Profiles: backlog seeded, {Backlog.Count} waiting");
    }

    public void Offer(Pawn pawn, ProfileTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (!Eligible(pawn)) return;
        Reseed();
        if (Backlog.Offer(pawn.thingIDNumber, trigger, Find.TickManager.TicksGame))
            LogTool.Debug($"Profiles: {pawn.LabelShort} ({pawn.thingIDNumber}) waits for a profile ({trigger})");
    }

    public void OfferAll(IEnumerable<Pawn> pawns, ProfileTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        foreach (var pawn in pawns.ToList()) Offer(pawn, trigger);
    }

    public PawnOrigin? Origin(int pawn) => Payload(PawnOrigin.Kind, pawn) is { } json ? PawnOrigin.FromJson(json) : null;

    public Persona? Persona(int pawn) => Payload(Profiles.Persona.Kind, pawn) is { } json ? Profiles.Persona.FromJson(json) : null;

    public PawnSaga? Saga(int pawn) => Payload(PawnSaga.Kind, pawn) is { } json ? PawnSaga.FromJson(json) : null;

    public ProfileRow? Notes(int pawn) => Payload(ProfileRow.Kind, pawn) is { } json ? ProfileRow.FromJson(json) : null;

    // Whether the player keeps the game's own backstory text in this pawn's Bio tab.
    public bool ShowsVanilla(int pawn) => Payload(ProfileView.Kind, pawn) is { } json && ProfileView.FromJson(json)?.Vanilla == true;

    public bool SetVanilla(int pawn, bool vanilla) => Store(ProfileView.Kind, pawn, new ProfileView(vanilla).ToJson());

    // The player's writes: each is a new version with the player as its source, cut to the stored caps.
    public bool WriteOrigin(int pawn, string childhood, string? adulthood) =>
        Store(PawnOrigin.Kind, pawn, new PawnOrigin(childhood, adulthood, ProfileSource.Player, Now).Clipped().ToJson());

    public bool WritePersona(int pawn, Persona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);
        var written = Store(Profiles.Persona.Kind, pawn, (persona with { Source = ProfileSource.Player, Tick = Now }).Clipped().ToJson());
        if (written && flight?.Pawn != pawn) Backlog.Completed(pawn);
        return written;
    }

    public bool WriteSaga(int pawn, PawnSaga? saga) => saga is not null && Store(PawnSaga.Kind, pawn, saga.ToJson());

    public bool WriteNotes(int pawn, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Store(ProfileRow.Kind, pawn, new ProfileRow(text.Trim().Length <= ProfileLimits.MaxNotes ? text.Trim() : text.Trim()[..ProfileLimits.MaxNotes], ProfileSource.Player, Now).ToJson());
    }

    // A new game: the starting colonists wait for profiles first, and the scenario's own text is kept as the
    // colony's seed for the chronicle's first entry.
    public void GameStarted()
    {
        Reseed();
        OfferAll(PawnsFinder.AllMaps_FreeColonists, ProfileTrigger.Joined);
        if (Session is not { } current) return;
        var seed = ColonySeedCapture.Capture(Find.TickManager.TicksGame);
        _ = current.SetState(ColonySeed.Kind, ColonySeed.Key, seed.ToJson());
        LogTool.Debug($"Profiles: colony seed stored for scenario '{seed.Scenario}' with {seed.Colonists.Count} colonists");
    }

    // The scheduled task: offers the colony's own people (a colonist who joined or was born, a prisoner taken, since
    // the last tick or before this load; the profiled ones cost a set lookup), gives up a job that never answered,
    // then starts the next waiting pawn while the server is Online and nothing else is being written.
    public void Tick()
    {
        if (Verse.Current.ProgramState != ProgramState.Playing) return;
        Reseed();
        if (Session is not { } current) return;
        OfferAll(PawnsFinder.AllMaps_FreeColonists, ProfileTrigger.Joined);
        OfferAll(PawnsFinder.AllMaps_PrisonersOfColony, ProfileTrigger.Captured);
        if (flight is { } running)
        {
            if (DateTime.UtcNow - running.Started < FlightLimit) return;
            LogTool.Warning($"Profiles: {running.Facts.Name} ({running.Pawn}) got no answer in {FlightLimit.TotalMinutes:0} minutes; given up");
            if (running.JobId is { } jobId) client.Cancel(jobId);
            End(running, completed: false);
        }
        if (!online()) return;
        for (var i = 0; i < TakesPerTick && Backlog.Take() is { } request; i++)
        {
            if (PawnLookup.Find(request.Pawn) is { } pawn && Begin(current, pawn, force: false)) return;
            Backlog.Failed(request.Pawn);
        }
    }

    // Writes the pawn's origin and persona now, out of turn, replacing any it has; false when no game, session or
    // server is there, a profile is being written, or the pawn cannot be reflected now.
    public bool ProfileNow(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (Verse.Current.ProgramState != ProgramState.Playing || !online()) return false;
        Reseed();
        if (Session is not { } current || flight is not null) return false;
        if (!Backlog.Claim(pawn.thingIDNumber)) return false;
        if (Begin(current, pawn, force: true)) return true;
        Backlog.Failed(pawn.thingIDNumber);
        return false;
    }

    // One saga entry for an event the pawn would tell its grandchildren about, from the consolidation that scored it
    // (SagaRules.Candidate) or a developer's request. A pawn without an origin and persona yet is offered first and
    // its entry written once they exist; one saga job per pawn runs at a time, and an event already in the saga is
    // skipped. Nothing starts while the server is not Online. Returns whether an entry was started or set to wait.
    public bool SagaFor(int pawn, long eventSeq)
    {
        if (Verse.Current.ProgramState != ProgramState.Playing || !online()) return false;
        Reseed();
        if (Session is not { } current || sagas.Contains(pawn)) return false;
        var saga = Saga(pawn);
        if (saga?.Holds(eventSeq) == true) return false;
        var origin = Origin(pawn);
        var persona = Persona(pawn);
        var subject = PawnLookup.Find(pawn);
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
        var entries = saga?.Entries ?? [];
        var now = (long)Find.TickManager.TicksGame;
        _ = Task.Run(() => SubmitSaga(current, pawn, eventSeq, now, facts, origin, persona, entries));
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
    public static bool BornInColony(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (pawn.story?.Childhood?.IsPlayerColonyChildBackstory == true) return true;
        if (pawn.records is null || pawn.ageTracker is null) return false;
        var colonist = (long)pawn.records.GetAsInt(RecordDefOf.TimeAsColonistOrColonyAnimal);
        return colonist > 0 && colonist >= pawn.ageTracker.AgeBiologicalTicks - GenDate.TicksPerDay;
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

    private bool Begin(LedgerSession current, Pawn pawn, bool force)
    {
        var id = pawn.thingIDNumber;
        var run = new Flight(current, id, Facts(pawn), force);
        if (!force && Origin(id) is { } origin)
        {
            flight = run;
            LogTool.Debug($"Profiles: {run.Facts.Name} ({id}) has an origin; writing the persona");
            return SubmitPersona(run, origin.Parts);
        }
        if (PawnReflection.Reflect(pawn) is not { } clean) return false;
        var draft = PawnDraft.RenderOrigin(PawnDigest.From(clean));
        flight = run;
        var jobId = client.Submit<JobResult.Origin>(
            new Job.Origin(id, run.Facts, draft),
            result => GameThread.Perform(() => OriginWritten(run, result)),
            (outcome, reason) => _ = GameThread.Perform(() => Unanswered(run, $"{outcome}: {reason}")));
        if (jobId is null)
        {
            flight = null;
            return false;
        }
        run.JobId = jobId;
        LogTool.Debug($"Profiles: writing {run.Facts.Name}'s ({id}) origin from a {draft.Length}-character draft");
        return true;
    }

    private bool SubmitPersona(Flight run, OriginParts origin)
    {
        var jobId = client.Submit<JobResult.Persona>(
            new Job.Persona(run.Pawn, run.Facts, origin),
            result => GameThread.Perform(() => PersonaWritten(run, result)),
            (outcome, reason) => _ = GameThread.Perform(() => Unanswered(run, $"{outcome}: {reason}")));
        if (jobId is null)
        {
            if (ReferenceEquals(flight, run)) flight = null;
            return false;
        }
        run.JobId = jobId;
        return true;
    }

    private bool IsLive(Flight run) => ReferenceEquals(flight, run) && ReferenceEquals(Session, run.Session);

    private void OriginWritten(Flight run, JobResult.Origin result)
    {
        if (!IsLive(run)) return;
        var origin = new PawnOrigin(result.Childhood, run.Facts.Adult ? result.Adulthood : null, ProfileSource.Model, Now).Clipped();
        if (origin.Childhood.Length == 0)
        {
            Unanswered(run, "the origin came back empty");
            return;
        }
        _ = Store(PawnOrigin.Kind, run.Pawn, origin.ToJson());
        LogTool.Debug($"Profiles: {run.Facts.Name}'s ({run.Pawn}) origin written");
        if (!run.Force && Persona(run.Pawn) is not null)
        {
            End(run, completed: true);
            return;
        }
        if (!SubmitPersona(run, origin.Parts)) Backlog.Failed(run.Pawn);
    }

    private void PersonaWritten(Flight run, JobResult.Persona result)
    {
        if (!IsLive(run)) return;
        var persona = (result.Value with { Source = ProfileSource.Model, Tick = Now }).Clipped();
        _ = Store(Profiles.Persona.Kind, run.Pawn, persona.ToJson());
        LogTool.Debug($"Profiles: {run.Facts.Name}'s ({run.Pawn}) persona written: {persona.Temperament}, {persona.Speech}, {persona.Outlook}");
        End(run, completed: true);
    }

    private void Unanswered(Flight run, string reason)
    {
        if (!ReferenceEquals(flight, run)) return;
        LogTool.Warning($"Profiles: {run.Facts.Name}'s ({run.Pawn}) profile was not written, {reason}");
        End(run, completed: false);
    }

    private void End(Flight run, bool completed)
    {
        if (!ReferenceEquals(flight, run)) return;
        flight = null;
        if (completed) Backlog.Completed(run.Pawn);
        else Backlog.Failed(run.Pawn);
        if (completed && waitingSagas.Remove(run.Pawn, out var eventSeq)) _ = SagaFor(run.Pawn, eventSeq);
    }

    // Worker: the server reads the event from the file, so the writer is flushed first; the event's tick dates the
    // entry, which keeps the saga in the order things happened.
    private void SubmitSaga(LedgerSession current, int pawn, long eventSeq, long now, ProfileFacts facts, PawnOrigin origin, Persona persona, IReadOnlyList<SagaEntry> entries)
    {
        long tick;
        try
        {
            if (!current.FlushAsync().Wait(TimeSpan.FromSeconds(5)))
                LogTool.Warning("Ledger writer is behind; the saga entry may not find its event");
            var found = current.Query.EventsBySeq([eventSeq]);
            tick = found.Count > 0 ? found[0].Tick : now;
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Profiles: the saga entry for pawn {pawn} could not read the ledger: {ex.Message}");
            _ = GameThread.Perform(() => sagas.Remove(pawn));
            return;
        }
        var job = new Job.Saga(current.File.Path, current.Chain, pawn, eventSeq, now, facts, origin.Parts, persona, entries, SagaLimits.MaxEntries);
        var jobId = client.Submit<JobResult.Saga>(
            job,
            result => GameThread.Perform(() => SagaWritten(current, pawn, entries, new SagaEntry(tick, result.Text, eventSeq), result.Retire)),
            (outcome, reason) => _ = GameThread.Perform(() =>
            {
                _ = sagas.Remove(pawn);
                LogTool.Warning($"Profiles: the saga entry for {facts.Name} ({pawn}) was not written, {outcome}: {reason}");
            }));
        if (jobId is null) _ = GameThread.Perform(() => sagas.Remove(pawn));
        else LogTool.Debug($"Profiles: writing a saga entry for {facts.Name} ({pawn}) from event {eventSeq}, {entries.Count} entries so far");
    }

    private void SagaWritten(LedgerSession current, int pawn, IReadOnlyList<SagaEntry> sent, SagaEntry candidate, int? retire)
    {
        _ = sagas.Remove(pawn);
        if (!ReferenceEquals(Session, current)) return;
        var merged = SagaRules.Merge(Saga(pawn), sent, candidate, retire, Now);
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
