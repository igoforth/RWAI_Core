using AICore.Ledger;
using Verse;

namespace AICore.Profiles;

// Runs NameMigration once per timeline and version, for a session's first ProfileService.Reseed: rows stored before names became
// placeholders (origins, personas, sagas, memories) get the same exact-name replacement a reply gets, against the
// names the game has now. Per pawn those are its own names, the colony's (with the player faction's name from before
// the player named it), its relatives' and the people its visible events name, as the events recorded them and as
// they are named now. The rows and the game's names are read on the game thread, the events and the replacement run
// on a worker, and the new versions are appended back on the game thread, each only when its row is still the one
// read (a row a job or the player wrote meanwhile is newer and already has placeholders). The mark row goes last,
// so a run cut short by a quit runs again, and replacing twice changes nothing.
public static class NameMigrationRunner
{
    public static void Start(LedgerSession session, Func<LedgerSession?> current, Action<string, int> written)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(written);
        try
        {
            if (session.LatestState(NameMigrationMark.Kind, NameMigrationMark.Key) is { } mark
                && NameMigrationMark.FromJson(mark.PayloadJson)?.Version >= NameMigrationMark.CurrentVersion) return;
            var rows = NameMigration.Kinds.SelectMany(session.Query.LatestStates).ToList();
            var tick = Current.ProgramState == ProgramState.Playing ? (long)Find.TickManager.TicksGame : 0;
            var known = new Dictionary<int, List<NamedText>>();
            foreach (var row in rows)
            {
                if (!int.TryParse(row.Key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var pawn) || known.ContainsKey(pawn)) continue;
                known[pawn] = [.. GameNames.ForJob(pawn, [], [], unnamed: true).Entries];
            }
            var directory = GameNames.Directory;
            _ = Task.Run(() => Plan(session, current, written, rows, known, directory, tick));
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Names: the placeholder migration could not start: {ex.Message}");
        }
    }

    private static void Plan(LedgerSession session, Func<LedgerSession?> current, Action<string, int> written, List<StateRow> rows,
        Dictionary<int, List<NamedText>> known, NameDirectory directory, long tick)
    {
        IReadOnlyList<MigratedRow> migrated;
        try
        {
            var sets = new Dictionary<int, NameSet>();
            foreach (var (pawn, names) in known)
            {
                var people = PayloadPeople.Names(session.Query.EventsBySeq(session.Query.PawnEventSeqs(pawn, 0))).Distinct().ToList();
                var now = people.SelectMany(p => NameKeys.PawnOf(p.Key) is { } id
                    ? new[] { directory.Resolve(NameKeys.Pawn(id)) is { } s ? new NamedText(NameKeys.Pawn(id), s) : null, directory.Resolve(NameKeys.PawnFull(id)) is { } f ? new NamedText(NameKeys.PawnFull(id), f) : null }
                    : []).OfType<NamedText>();
                sets[pawn] = new NameSet([.. names, .. people, .. now]);
            }
            migrated = NameMigration.Plan(rows, pawn => sets.TryGetValue(pawn, out var set) ? set : NameSet.Empty);
        }
        catch (Exception ex)
        {
            LogTool.Warning($"Names: the placeholder migration could not read the ledger: {ex.Message}");
            return;
        }
        _ = GameThread.Perform(() => Apply(session, current, written, migrated, rows.Count, tick));
    }

    private static void Apply(LedgerSession session, Func<LedgerSession?> current, Action<string, int> written, IReadOnlyList<MigratedRow> migrated, int read, long tick)
    {
        if (!ReferenceEquals(current(), session)) return;
        var appended = 0;
        foreach (var row in migrated)
        {
            if (session.LatestState(row.Kind, row.Key)?.Seq != row.ReadSeq) continue;
            if (session.SetState(row.Kind, row.Key, row.PayloadJson) <= 0) continue;
            appended++;
            if (int.TryParse(row.Key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var pawn)) written(row.Kind, pawn);
        }
        _ = session.SetState(NameMigrationMark.Kind, NameMigrationMark.Key, new NameMigrationMark(NameMigrationMark.CurrentVersion, tick).ToJson());
        LogTool.Message($"Names: stored names in {appended} of {read} rows replaced by placeholders");
    }
}
