using System.Globalization;
using AICore.Ledger;
using AICore.Profiles;
using RimWorld;
using Verse;

namespace AICore.Profiles;

// The mod's side of profiles: the backlog of pawns waiting for one, seeded per ledger session from the profile
// rows already written, fed by the first-relevance hooks (ProfilePatches), and the profile rows themselves read
// and written through the session. Game thread only.
public sealed class ProfileService
{
    private readonly Func<LedgerSession?> session;
    private LedgerSession? seededFor;

    public ProfileService(Func<LedgerSession?> session)
    {
        ArgumentNullException.ThrowIfNull(session);
        this.session = session;
    }

    public ProfileBacklog Backlog { get; } = new();

    public LedgerSession? Session => session();

    // The pawn ids whose profile rows are visible to the session, from the rows' keys.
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

    // A new session starts the backlog over from the ledger's profile rows.
    public void Reseed()
    {
        var current = Session;
        if (ReferenceEquals(current, seededFor)) return;
        seededFor = current;
        Backlog.Clear();
        if (current is null) return;
        Backlog.Seed(ProfiledIds(current.Query.LatestStates(ProfileRow.Kind)));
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

    public ProfileRow? Read(int pawn)
    {
        var row = Session?.LatestState(ProfileRow.Kind, ProfileRow.Key(pawn));
        return row is null ? null : ProfileRow.FromJson(row.PayloadJson);
    }

    // The player's text becomes the pawn's current profile; later refinements treat it as authoritative.
    public bool Write(int pawn, string text, ProfileSource source)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Session is not { } current) return false;
        _ = current.SetState(ProfileRow.Kind, ProfileRow.Key(pawn), new ProfileRow(text.Trim(), source, Find.TickManager.TicksGame).ToJson());
        Backlog.Completed(pawn);
        return true;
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
