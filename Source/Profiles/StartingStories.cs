using RimWorld;
using Verse;

namespace AICore.Profiles;

// The new-game screen's side of origins: while the player picks the starting pawns (Page_ConfigureStartingPawns),
// each pawn's origin and its Bio parts are written before any game or ledger exists, the selected pawn first and the
// other starting pawns one at a time behind it (StartingStoryBoard decides; at most two jobs at once, within what the
// provider answers at once). A pawn is reflected as in a game (PawnReflection: on the new-game screen the game holds the
// starting pawns as temporary pawns, its world and factions exist, its map and colony do not), its draft rendered in
// the game's language and closed with a founder's encounter from the scenario and the starting tile; write_origin and
// split_origin are the jobs ProfileService sends. Answers are held in memory, their names already placeholders
// against the names the job had, and checked against the job and the facts they were written for, so a pawn whose
// backstories changed meanwhile never takes the old answer (its job is cancelled when the change is seen). The Bio
// rows' tooltips read the held parts (BioBackstory), a mark beside them shows each story's progress (StartingStoryMark). When the
// game starts, Persist hands the founders' origins to ProfileService as the model's rows, so the chain there goes on
// at the split (when only the text came back) or the persona; the rest is forgotten. Nothing reaches a save. Game
// thread only.
public sealed class StartingStories(Func<bool> writable, Func<bool> allowed, JobClient client)
{
    private const int MaxInFlight = 2;

    private readonly Func<bool> isWritable = writable;
    private readonly StartingStoryBoard board = new();
    private Game? game;
    private int updatedFrame = -1;

    public StartingStoryBoard Board => board;

    // Whether stories can be written now: the runtime is Online and, on a hosted provider, the notice was read. Asks
    // nothing; allowed, asked only when a story is due, also shows the notice the first time it is not read.
    public bool Writable => isWritable();

    // A new game being set up from the scenario entry, its world made and its starting pawns generated: the time the
    // new-game screen shows them. Never while a save loads.
    public static bool Configuring =>
        Current.ProgramState == ProgramState.Entry
        && Current.Game?.InitData is { startingAndOptionalPawns.Count: > 0 } data
        && data.gameToLoad.NullOrEmpty()
        && Find.World is not null;

    // The pawn the new-game screen's character page shows, or null when that page is not open.
    public static Pawn? Selected()
    {
        if (!Configuring || Find.WindowStack?.WindowOfType<Page_ConfigureStartingPawns>() is not { } page) return null;
        var pawns = Find.GameInitData.startingAndOptionalPawns;
        return page.curPawnIndex >= 0 && page.curPawnIndex < pawns.Count ? pawns[page.curPawnIndex] : null;
    }

    // The fingerprints worked out this frame, which the chip, the mark and every tooltip ask again.
    private static readonly Dictionary<int, string> fingerprints = [];
    private static int fingerprintFrame = -1;

    // What a pawn's origin is written from (StartingFingerprint), once per pawn per frame.
    public static string Fingerprint(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (UnityEngine.Time.frameCount != fingerprintFrame)
        {
            fingerprints.Clear();
            fingerprintFrame = UnityEngine.Time.frameCount;
        }
        if (fingerprints.TryGetValue(pawn.thingIDNumber, out var known)) return known;
        var fingerprint = Compute(pawn);
        fingerprints[pawn.thingIDNumber] = fingerprint;
        return fingerprint;
    }

    private static string Compute(Pawn pawn) =>
        StartingFingerprint.Of(
            pawn.story?.Childhood?.defName,
            pawn.story?.Adulthood?.defName,
            pawn.gender.ToString(),
            pawn.ageTracker?.AgeBiologicalYears ?? 0,
            (pawn.story?.traits?.allTraits ?? []).Select(t => t.def.defName + ":" + t.Degree.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            pawn.genes?.XenotypeLabel,
            (pawn.genes?.GenesListForReading ?? []).Select(g => g.def.defName),
            UpdateLanguage.ActiveLanguage);

    // The screen's frame: forgets pawns no longer listed, voids the stories whose facts changed (cancelling their
    // jobs), and starts the next story due. Once per frame however often the page draws.
    public void Update(IList<Pawn> pawns, int startingCount, Pawn? selected)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        if (!UnityData.IsInMainThread || UnityEngine.Time.frameCount == updatedFrame) return;
        updatedFrame = UnityEngine.Time.frameCount;
        if (!ReferenceEquals(game, Current.Game))
        {
            Cancel(board.Clear());
            game = Current.Game;
        }
        var now = DateTime.UtcNow;
        var listed = pawns.Where(p => p is not null && ProfileService.Eligible(p)).ToList();
        Cancel(board.Retain([.. listed.Select(p => p.thingIDNumber)]));
        foreach (var pawn in listed)
        {
            if (board.Observe(pawn.thingIDNumber, Fingerprint(pawn), now) is { } stale)
            {
                client.Cancel(stale);
                LogTool.Debug($"Starting stories: {pawn.LabelShort} ({pawn.thingIDNumber}) changed; its story is written again");
            }
        }
        foreach (var overdue in board.Overdue(now, ProfileService.FlightLimit))
        {
            client.Cancel(overdue);
            LogTool.Warning($"Starting stories: job {overdue} had no answer in {ProfileService.FlightLimit.TotalMinutes:0} minutes; its story can be tried again");
        }
        var others = listed.Where(p => pawns.IndexOf(p) < startingCount).Select(p => p.thingIDNumber).ToList();
        var chosen = selected is not null && listed.Contains(selected) ? selected.thingIDNumber : (int?)null;
        if (board.Next(chosen, others, now, Math.Min(MaxInFlight, client.MaxConcurrentJobs)) is not { } next) return;
        if (!allowed()) return;
        if (listed.Find(p => p.thingIDNumber == next) is { } due) Begin(due, now);
    }

    // The player's "try again" for one pawn.
    public void Retry(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if (!board.Retry(pawn.thingIDNumber, DateTime.UtcNow, out var cancel)) return;
        if (cancel is { } jobId) client.Cancel(jobId);
        LogTool.Debug($"Starting stories: writing {pawn.LabelShort}'s ({pawn.thingIDNumber}) story again");
    }

    // The pawn's story for its facts now, or null.
    public StartingStory? StoryOf(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return board.Of(pawn.thingIDNumber) is { } story && string.Equals(story.Fingerprint, Fingerprint(pawn), StringComparison.Ordinal) ? story : null;
    }

    // The pawn's held origin with the current names, for its facts now.
    public PawnOrigin? Origin(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return GameNames.Render(board.OriginFor(pawn.thingIDNumber, Fingerprint(pawn)));
    }

    // The game started from this screen: each founder's held origin is stored as its origin row (ProfileService
    // .AdoptOrigin), then everything is forgotten and the jobs still out are cancelled; their pawns follow the in-game
    // path. Returns how many origins were stored.
    public int Persist(ProfileService profiles, IEnumerable<Pawn> founders)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(founders);
        var stored = 0;
        var tick = (long)Find.TickManager.TicksGame;
        foreach (var pawn in founders.ToList())
        {
            if (pawn is null || !ProfileService.Eligible(pawn)) continue;
            // the story as the screen last saw the pawn: a scenario part that changes the pawn as the game starts
            // does not void what was written while the player chose
            if (board.Of(pawn.thingIDNumber)?.Origin is { } origin && profiles.AdoptOrigin(pawn.thingIDNumber, origin with { Tick = tick }))
            {
                stored++;
                LogTool.Debug($"Starting stories: {pawn.LabelShort}'s ({pawn.thingIDNumber}) origin kept{(origin.HasParts ? "" : ", its split still to come")}");
            }
        }
        Forget();
        return stored;
    }

    // Leaving the new-game screen for the main menu forgets what it held (scheduled task).
    public void Idle()
    {
        if (Current.Game is null && board.Count > 0) Forget();
    }

    public void Forget()
    {
        Cancel(board.Clear());
        game = null;
    }

    private void Cancel(IEnumerable<uint> jobs)
    {
        foreach (var jobId in jobs) client.Cancel(jobId);
    }

    // write_origin for the pawn's facts as they stand, from the draft the in-game chain would send. A pawn the screen
    // cannot read fails its story (and waits for the player's retry) rather than being tried every frame.
    private void Begin(Pawn pawn, DateTime now)
    {
        var id = pawn.thingIDNumber;
        var fingerprint = board.Of(id)?.Fingerprint ?? Fingerprint(pawn);
        try
        {
            Submit(pawn, id, fingerprint, now);
        }
#pragma warning disable CA1031 // a race or comp from another mod may not read pre-game; the story fails and can be retried
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _ = board.Failed(id, fingerprint, null, ex.Message, now);
            LogTool.Warning($"Starting stories: {pawn.LabelShort}'s ({id}) story could not be started: {ex}");
        }
    }

    private void Submit(Pawn pawn, int id, string fingerprint, DateTime now)
    {
        if (PawnReflection.Reflect(pawn) is not { } clean)
        {
            _ = board.Failed(id, fingerprint, null, "the pawn could not be read", now);
            return;
        }
        var facts = ProfileService.Facts(pawn);
        var names = GameNames.ForJob(id, [], []).With(GameNames.People(clean));
        var draft = PawnDraft.RenderOrigin(PawnDigest.From(clean), DraftLabels.Draft);
        var made = !facts.BornInColony && ProfileService.Beginning(pawn) == ColonyBeginning.Made;
        var language = UpdateLanguage.ActiveLanguage;
        uint? jobId = null;
        jobId = client.Submit<JobResult.Origin>(
            new Job.Origin(id, facts, draft, Encounter(pawn), made),
            result => GameThread.Perform(() => OriginWritten(id, fingerprint, jobId!.Value, facts, names, result, language)),
            (outcome, reason) => _ = GameThread.Perform(() => Unanswered(id, fingerprint, jobId!.Value, $"{outcome}: {reason}")),
            language);
        if (jobId is not { } submitted)
        {
            _ = board.Failed(id, fingerprint, null, "the job queue is full", now);
            return;
        }
        _ = board.Started(id, fingerprint, submitted, now);
        LogTool.Debug($"Starting stories: writing {facts.Name}'s ({id}) origin from a {draft.Length}-character draft");
    }

    // The founder's encounter the origin closes with, as the game will store it once the colony exists, from what the
    // new-game screen knows: the scenario and the starting tile's land (no settlement name yet).
    private static string Encounter(Pawn pawn)
    {
        var seed = ColonySeedCapture.Capture(0);
        var tile = Find.GameInitData.startingTile;
        var biome = tile.Valid ? tile.Tile?.PrimaryBiome?.label?.StripTags() : null;
        var where = new EncounterWhere(EncounterPlace.Home, Biome: string.IsNullOrWhiteSpace(biome) ? null : biome, Tile: tile.Valid ? tile.tileId : null);
        return PawnEncounter.Founder(seed, where, pawn.Faction?.Name, pawn.KindLabel, 0).Render(DraftLabels.Encounter);
    }

    private void OriginWritten(int pawn, string fingerprint, uint jobId, ProfileFacts facts, NameSet names, JobResult.Origin result, SupportedLanguage language)
    {
        var now = DateTime.UtcNow;
        var written = new PawnOrigin(result.Text, Source: ProfileSource.Model, Language: language).Clipped();
        if (written.Text.Length == 0)
        {
            _ = board.Failed(pawn, fingerprint, jobId, "the origin came back empty", now);
            return;
        }
        if (!board.OriginWritten(pawn, fingerprint, jobId, StoredNames.Map(written, names.Tokenize), now)) return;
        uint? splitId = null;
        splitId = client.Submit<JobResult.OriginSplit>(
            new Job.OriginSplit(pawn, facts, written.Text),
            split => GameThread.Perform(() => SplitWritten(pawn, fingerprint, splitId!.Value, facts, names, split, language)),
            (outcome, reason) => _ = GameThread.Perform(() => Unanswered(pawn, fingerprint, splitId!.Value, $"{outcome}: {reason}")),
            language);
        if (splitId is { } submitted) _ = board.SplitStarted(pawn, fingerprint, submitted);
        else _ = board.Failed(pawn, fingerprint, null, "the job queue is full", now);
        LogTool.Debug($"Starting stories: {facts.Name}'s ({pawn}) origin written, {written.Text.Length} characters; splitting it");
    }

    private void SplitWritten(int pawn, string fingerprint, uint jobId, ProfileFacts facts, NameSet names, JobResult.OriginSplit result, SupportedLanguage language)
    {
        var now = DateTime.UtcNow;
        if (board.Of(pawn) is not { Origin: { } held } story || story.JobId != jobId) return;
        var parts = held with
        {
            Childhood = Part(names, result.Childhood),
            Adulthood = facts.Adult ? Part(names, result.Adulthood) : null,
            PartsStale = false,
            PartsLanguage = language,
            Openness = result.Openness is { } openness ? new(openness) : null,
        };
        if (!parts.HasParts)
        {
            _ = board.Failed(pawn, fingerprint, jobId, "the split came back empty", now);
            return;
        }
        if (board.SplitWritten(pawn, fingerprint, jobId, parts, now)) LogTool.Debug($"Starting stories: {facts.Name}'s ({pawn}) story is ready");
    }

    private void Unanswered(int pawn, string fingerprint, uint jobId, string reason)
    {
        if (board.Failed(pawn, fingerprint, jobId, reason, DateTime.UtcNow))
            LogTool.Warning($"Starting stories: pawn {pawn}'s story was not written, {reason}");
    }

    // One of the Bio tab's texts as ProfileService stores it: cut to its cap, then its names replaced; null when empty.
    private static string? Part(NameSet names, string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : names.Tokenize(ProfileText.Clip(text, ProfileLimits.MaxOriginPart));
}
