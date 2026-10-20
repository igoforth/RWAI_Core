using AICore.Ledger;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AICore.Profiles;

// The game's side of encounter rows (PawnEncounter): where and how the player first met each pawn, written once per
// pawn. The scopes are the incident (IncidentWorker.TryExecute) and the quest signal (Quest.Notify_SignalReceived)
// patches in ProfilePatches; the sighting is the Notify_PawnsSeenByPlayer postfix, held by the innermost scope until it
// closes so the incident's letter (sent after the sighting) completes it; Letter takes each archived letter. Ensure
// writes the row of a pawn the game never showed through that hook (a colonist or prisoner already present, a pawn the
// backlog takes): a founder gets the colony seed, a pawn the colony made (ColonyBeginnings) the Created cause, anyone
// else the fallback of its own faction and kind where it is now. A pawn born in the colony gets none. Rows are stored
// with name placeholders against the pawns the scope saw and the colony's names. Game thread only.
public sealed class EncounterRecorder(Func<LedgerSession?> session)
{
    private sealed record IncidentScope(IncidentDef Def, IncidentParms Parms);

    private sealed record QuestScope(Quest Quest);

    private readonly EncounterFrames frames = new();
    private readonly HashSet<int> known = [];
    private readonly Dictionary<int, IReadOnlyList<NamedText>> pendingNames = [];
    private bool faulted;
    private LedgerSession? seededFor;

    public static bool Capturing => Current.ProgramState == ProgramState.Playing && UnityData.IsInMainThread;

    public int Written { get; private set; }

    public void Reseed()
    {
        var current = session();
        if (ReferenceEquals(current, seededFor)) return;
        seededFor = current;
        known.Clear();
        if (current is null) return;
        known.UnionWith(ProfileService.ProfiledIds(current.Query.LatestStates(PawnEncounter.Kind)));
    }

    public bool Has(int pawn)
    {
        Reseed();
        return known.Contains(pawn);
    }

    // The stored row, its placeholders as stored.
    public PawnEncounter? Read(int pawn) =>
        session()?.LatestState(PawnEncounter.Kind, PawnEncounter.Key(pawn)) is { } row ? PawnEncounter.FromJson(row.PayloadJson) : null;

    // The row with the current names, as the origin job takes it.
    public static string Render(PawnEncounter encounter) => StoredNames.Map(encounter, GameNames.Render).Render(DraftLabels.Encounter);

    public void EnterIncident(IncidentDef def, IncidentParms parms) => frames.Push(new IncidentScope(def, parms));

    public void EnterQuest(Quest quest) => frames.Push(new QuestScope(quest));

    // Closes the innermost scope: its sightings are written with the how its context gives and the first letter it was
    // sent. An incident's how lingers for the sightings that follow its TryExecute while the game stands still; a quest's
    // only when the signal did something (a letter or a sighting), since every quest hears every signal.
    public void Exit()
    {
        Guard(() =>
        {
            if (frames.Pop() is not { } closed) return;
            if (closed.Context is QuestScope && !closed.Touched) return;
            var how = How(closed);
            frames.Linger(how, Find.TickManager.TicksGame);
            if (closed.Seen.Count == 0) return;
            List<NamedText> names = [.. closed.Seen.SelectMany(s => pendingNames.GetValueOrDefault(s.Pawn) ?? [])];
            foreach (var sighting in closed.Seen)
            {
                _ = pendingNames.Remove(sighting.Pawn);
                Write(sighting.Pawn, sighting.With(how), names);
            }
        });
    }

    public void Letter(string? label, string? text)
    {
        if (frames.Depth == 0) return;
        frames.Letter(Plain(label), Plain(text));
    }

    // The pawns Notify_PawnsSeenByPlayer was handed; only those it marked seen count (it skips a fogged one).
    public void Seen(IReadOnlyList<Pawn> pawns)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        Guard(() =>
        {
            Reseed();
            if (session() is null) return;
            var tick = (long)Find.TickManager.TicksGame;
            var fallbackMap = frames.Innermost is IncidentScope { Parms.target: Map target } ? target : null;
            foreach (var pawn in pawns)
            {
                if (pawn is null || !ProfileService.Eligible(pawn) || pawn.relations?.everSeenByPlayer != true) continue;
                var id = pawn.thingIDNumber;
                if (known.Contains(id) || ProfileService.BornInColony(pawn)) continue;
                var sighting = Sighting(pawn, tick, fallbackMap);
                var names = GameNames.Of(pawn).ToList();
                if (ProfileService.Beginning(pawn) == ColonyBeginning.Made)
                {
                    Write(id, sighting.With(new EncounterHow(EncounterCause.Created)), names);
                    continue;
                }
                if (frames.Hold(sighting))
                {
                    pendingNames[id] = names;
                    continue;
                }
                Write(id, sighting.With(frames.Lingering(tick) ?? EncounterHow.Unknown), names);
            }
        });
    }

    // The colony's founders, when a new game starts.
    public void Founders(IEnumerable<Pawn> pawns, ColonySeed seed)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        ArgumentNullException.ThrowIfNull(seed);
        Reseed();
        var tick = (long)Find.TickManager.TicksGame;
        foreach (var pawn in pawns.ToList())
        {
            if (!ProfileService.Eligible(pawn) || known.Contains(pawn.thingIDNumber)) continue;
            Write(pawn.thingIDNumber, PawnEncounter.Founder(seed, Where(pawn, null), pawn.Faction?.Name, pawn.KindLabel, tick), GameNames.Of(pawn));
        }
    }

    public void Sweep(IEnumerable<Pawn> pawns)
    {
        ArgumentNullException.ThrowIfNull(pawns);
        Reseed();
        if (session() is null) return;
        ColonySeed? seed = null;
        // a copy: PawnsFinder hands out its cached list, which a write's own PawnsFinder calls rebuild mid-loop
        foreach (var pawn in pawns.ToList())
        {
            if (pawn is null || known.Contains(pawn.thingIDNumber)) continue;
            Ensure(pawn, ref seed);
        }
    }

    // Writes the pawn's row when it has none and was not born in the colony.
    public void Ensure(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        ColonySeed? seed = null;
        Reseed();
        Ensure(pawn, ref seed);
    }

    private void Ensure(Pawn pawn, ref ColonySeed? seed)
    {
        if (!ProfileService.Eligible(pawn) || known.Contains(pawn.thingIDNumber) || ProfileService.BornInColony(pawn)) return;
        var tick = (long)Find.TickManager.TicksGame;
        if (Founder(pawn, tick))
        {
            seed ??= StoredSeed() ?? ColonySeedCapture.Capture(tick);
            Write(pawn.thingIDNumber, PawnEncounter.Founder(seed, Where(pawn, null), pawn.Faction?.Name, pawn.KindLabel, tick), GameNames.Of(pawn));
            return;
        }
        // a pawn the game never marked seen (some joiners) still takes the incident that just ended, when one lingers;
        // a fresh colonist that nothing brought, standing on a home map, was made there (a creation station's android,
        // a printed or vat-grown body), as is one whose grown body has lived its whole life as the colony's
        var lingering = frames.Lingering(tick);
        var made = ProfileService.Beginning(pawn, framed: frames.Busy(tick, EncounterLimits.MadeQuietTicks), founder: false) == ColonyBeginning.Made;
        var how = made ? new EncounterHow(EncounterCause.Created) : lingering ?? EncounterHow.Unknown;
        Write(pawn.thingIDNumber, Sighting(pawn, tick, null).With(how), GameNames.Of(pawn));
    }

    // A free colonist who has been one for the whole game, give or take a day.
    private static bool Founder(Pawn pawn, long tick) =>
        pawn.IsFreeColonist && pawn.records is { } records && records.GetAsInt(RecordDefOf.TimeAsColonistOrColonyAnimal) >= tick - GenDate.TicksPerDay;

    private ColonySeed? StoredSeed() =>
        session()?.LatestState(ColonySeed.Kind, ColonySeed.Key) is { } row ? ColonySeed.FromJson(row.PayloadJson) : null;

    private void Write(int pawn, PawnEncounter encounter, IEnumerable<NamedText> names)
    {
        if (known.Contains(pawn) || session() is not { } current) return;
        var tokens = new NameSet(names.Concat(GameNames.Colony()));
        if (current.SetState(PawnEncounter.Kind, PawnEncounter.Key(pawn), StoredNames.Map(encounter, tokens.Tokenize).ToJson()) <= 0) return;
        _ = known.Add(pawn);
        Written++;
        LogTool.Debug($"Encounter of pawn {pawn}: {encounter.Render()}");
    }

    private static EncounterSighting Sighting(Pawn pawn, long tick, Map? fallbackMap) =>
        new(pawn.thingIDNumber, Where(pawn, fallbackMap), pawn.Faction?.Name, pawn.KindLabel, tick);

    private static EncounterHow How(EncounterFrames.Closed closed) => closed.Context switch
    {
        IncidentScope incident => new EncounterHow(
            EncounterCause.Incident,
            incident.Def.defName,
            Plain(incident.Def.label),
            incident.Parms.faction?.Name,
            incident.Parms.raidStrategy is { } strategy ? Plain(strategy.label) ?? strategy.defName : null,
            incident.Parms.raidArrivalMode is { } arrival ? Plain(arrival.label) ?? arrival.defName : null,
            closed.LetterLabel,
            closed.Letter),
        QuestScope quest => new EncounterHow(
            EncounterCause.Quest,
            quest.Quest.root?.defName,
            Plain(quest.Quest.name),
            LetterLabel: closed.LetterLabel,
            Letter: closed.Letter ?? Plain(quest.Quest.description.RawText)),
        _ => EncounterHow.Unknown,
    };

    public static EncounterWhere Where(Pawn pawn, Map? fallbackMap)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        if ((pawn.MapHeld ?? fallbackMap) is { } map) return Where(map);
        if (pawn.GetCaravan() is { } caravan)
        {
            var faction = caravan.Faction is { IsPlayer: false } other ? other.Name : null;
            return new EncounterWhere(EncounterPlace.Caravan, Faction: faction, Biome: Biome(caravan.Tile), Tile: caravan.Tile.Valid ? caravan.Tile.tileId : null);
        }
        return new EncounterWhere(EncounterPlace.World);
    }

    public static EncounterWhere Where(Map map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var biome = Plain(map.Biome?.label);
        int? tile = map.Tile.Valid ? map.Tile.tileId : null;
        if (map.Parent is not { } parent) return new EncounterWhere(map.IsPlayerHome ? EncounterPlace.Home : EncounterPlace.Map, null, null, biome, tile);
        var faction = parent.Faction?.Name;
        if (map.IsPlayerHome) return new EncounterWhere(EncounterPlace.Home, parent is Settlement home ? home.Name : parent.Label, null, biome, tile);
        if (map.IsPocketMap) return new EncounterWhere(EncounterPlace.PocketMap, parent.Label, faction, biome, tile);
        return parent switch
        {
            Settlement settlement => new EncounterWhere(EncounterPlace.Settlement, settlement.Name ?? settlement.Label, faction, biome, tile),
            Site site => new EncounterWhere(EncounterPlace.Site, site.Label, faction, biome, tile),
            Camp camp => new EncounterWhere(EncounterPlace.Camp, camp.Label, faction, biome, tile),
            _ when map.IsTempIncidentMap => new EncounterWhere(EncounterPlace.TemporaryMap, null, faction, biome, tile),
            _ when map.Tile.Valid && map.Tile.LayerDef?.isSpace == true => new EncounterWhere(EncounterPlace.Space, parent.Label, faction, biome, tile),
            _ => new EncounterWhere(EncounterPlace.Map, parent.Label, faction, biome, tile),
        };
    }

    private static string? Biome(PlanetTile tile) => tile.Valid ? Plain(tile.Tile?.PrimaryBiome?.label) : null;

    private static string? Plain(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.StripTags().Trim();

    // A failing capture is logged once and never reaches the game's own code.
    private void Guard(Action capture)
    {
        try
        {
            capture();
        }
        catch (Exception ex)
        {
            if (faulted) return;
            faulted = true;
            LogTool.Error($"Encounter capture failed and is skipped where it fails again: {ex}");
        }
    }
}
