using AICore.Ledger;
using Verse;

namespace AICore;

// The save's token for the ledger: which timeline it belongs to and the ledger seq at the moment it was written,
// with a manifest that describes the ledger's contents (mod version, world seed, counts) and, optionally, a
// portable snapshot of the state needed to continue the game where this ledger is not at hand. The save never
// carries the history itself.
//
// The game instantiates it: Game() and Game.ExposeData (LoadingVars) both call FillComponents, which runs
// Activator.CreateInstance(type, game) for every non-abstract GameComponent subclass. FinalizeInit runs from both
// InitNewGame and LoadGame after the world and maps exist and before ProgramState becomes Playing, so the ledger
// session is open before any patch can read or write through it.
//
// Saving: the token is taken in ExposeData itself rather than in a postfix on GameDataSaveLoader.SaveGame, because
// the watermark has to be inside the file being written, and by the time a postfix runs SafeSaver has already
// renamed the new file into place. The SaveGame prefix only supplies the file name for the save point.
#pragma warning disable CS9113 // FillComponents constructs every component with the Game as the single argument
public sealed class GameComponent_RWAI(Game game) : GameComponent
#pragma warning restore CS9113
{
    public const int TokenVersion = 1;
    public static readonly TimeSpan SaveFlushTimeout = TimeSpan.FromSeconds(5);

    private string timelineId = "";
    private long watermark;
    private int tokenVersion;
    private string modVersion = "";
    private string worldSeed = "";
    private int stateCount;
    private int eventCount;
    private string? snapshot;

    public static GameComponent_RWAI? Current => Verse.Current.Game?.GetComponent<GameComponent_RWAI>();

    public string TimelineId => timelineId;

    public long Watermark => watermark;

    public int StoredTokenVersion => tokenVersion;

    public string ModVersion => modVersion;

    public string WorldSeed => worldSeed;

    public int StateCount => stateCount;

    public int EventCount => eventCount;

    public bool HasSnapshot => !string.IsNullOrEmpty(snapshot);

    // Null for a save written without a token (a new game, or one saved while the mod was absent or disabled).
    public SaveToken? Token => timelineId.Length == 0 ? null : new SaveToken(timelineId, watermark);

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.Saving && AICoreMod.Ledger is { } host)
        {
            PrepareForSave(host.Session, host.PendingSaveName, AICoreMod.Settings?.IncludeSnapshotInSaves ?? true,
                typeof(AICoreMod).Assembly.GetName().Version?.ToString() ?? "", DateTime.UtcNow);
        }

        Scribe_Values.Look(ref tokenVersion, "tokenVersion", 0);
        Scribe_Values.Look(ref timelineId, "timelineId", "");
        Scribe_Values.Look(ref watermark, "watermark", 0L);
        Scribe_Values.Look(ref modVersion, "modVersion", "");
        Scribe_Values.Look(ref worldSeed, "worldSeed", "");
        Scribe_Values.Look(ref stateCount, "stateCount", 0);
        Scribe_Values.Look(ref eventCount, "eventCount", 0);
        Scribe_Values.Look(ref snapshot, "snapshot");
        timelineId ??= "";
        modVersion ??= "";
        worldSeed ??= "";
    }

    public override void FinalizeInit()
    {
        if (AICoreMod.Ledger is not { } host) return;
        worldSeed = Find.World?.info?.seedString ?? worldSeed;
        var session = host.Attach(worldSeed, Token, snapshot, DateTime.UtcNow);
        if (session is null) return;
        var resolution = session.Resolution;
        ApplyResolution(resolution);
        LogTool.Message($"Ledger {session.File.Path}: timeline {resolution.TimelineId} {resolution.Outcome} at seq {resolution.Head}, chain depth {session.Chain.Depth}"
            + (resolution.ParentId is null ? "" : $", forked from {resolution.ParentId} at {resolution.ForkSeq}"));
    }

    // The resolved timeline is what the next save carries; the blob the save came with has done its job.
    internal void ApplyResolution(TimelineResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        timelineId = resolution.TimelineId;
        watermark = resolution.Head;
        snapshot = null;
    }

    // Records the save point and fills the token. Without a session (ledger unavailable) the token stays as it was
    // loaded, since it still describes the ledger as of the last session that had it.
    internal void PrepareForSave(LedgerSession? session, string? saveName, bool includeSnapshot, string version, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(version);
        tokenVersion = TokenVersion;
        modVersion = version;
        if (session is null) return;

        timelineId = session.TimelineId;
        watermark = session.SavePoint(saveName, now, SaveFlushTimeout);
        if (includeSnapshot)
        {
            var built = session.BuildSnapshot(version, worldSeed, watermark);
            stateCount = built.Manifest.StateCount;
            eventCount = built.Manifest.EventCount;
            snapshot = built.Encode();
            LogTool.Debug($"Save snapshot: {stateCount} state rows, {eventCount} events, {built.RawBytes} bytes raw, {snapshot.Length} base64");
        }
        else
        {
            stateCount = session.Query.AllLatestStates().Count;
            eventCount = session.Projection.Count;
            snapshot = null;
        }
    }
}
