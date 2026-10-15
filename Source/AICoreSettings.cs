using Verse;

namespace AICore;

// Persisted data only. Starting and stopping the runtime is the job of the page or dialog that changes it.
public class AICoreSettings : ModSettings
{
    private bool enabled;
    private bool autoUpdateCheck;
    private ModelSize activeModelSize;
    private bool includeSnapshotInSaves = true;
    private bool recordEvents = true;
    private EndpointMode endpointMode;
    private string tcpHost = ServerEndpoint.DefaultTcpHost;
    private int tcpPort = ServerEndpoint.DefaultTcpPort;

    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    public bool AutoUpdateCheck
    {
        get => autoUpdateCheck;
        set => autoUpdateCheck = value;
    }

    public ModelSize ActiveModelSize
    {
        get => activeModelSize;
        set => activeModelSize = value;
    }

    // Whether a save carries the portable ledger snapshot (state and recent events, bounded) for play on another machine.
    public bool IncludeSnapshotInSaves
    {
        get => includeSnapshotInSaves;
        set => includeSnapshotInSaves = value;
    }

    // Whether the perception hooks write what happens in the colony (letters, deaths, breaks, raids, tales, notable
    // interactions and strong memories) to the ledger, which is what pawn memories are consolidated from.
    public bool RecordEvents
    {
        get => recordEvents;
        set => recordEvents = value;
    }

    // How the mod reaches the server: a pipe the mod picks at launch, or the TCP address below. A change applies to
    // the next launch of the server.
    public EndpointMode Connection
    {
        get => endpointMode;
        set => endpointMode = value;
    }

    public string TcpHost
    {
        get => tcpHost;
        set => tcpHost = value;
    }

    public int TcpPort
    {
        get => tcpPort;
        set => tcpPort = value;
    }

    // The welcome dialog's answer.
    public void ApplyFirstRun(FirstRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        enabled = result.Enabled;
        autoUpdateCheck = result.AutoUpdate;
        activeModelSize = result.ModelSize;
        Write();
    }

    public override void ExposeData()
    {
        base.ExposeData();

        Scribe_Values.Look(ref enabled, "enabled", false);
        Scribe_Values.Look(ref autoUpdateCheck, "autoUpdateCheck", false);
        Scribe_Values.Look(ref activeModelSize, "activeModelSize", ModelSize.MINI);
        Scribe_Values.Look(ref includeSnapshotInSaves, "includeSnapshotInSaves", true);
        Scribe_Values.Look(ref recordEvents, "recordEvents", true);
        Scribe_Values.Look(ref endpointMode, "endpointMode", EndpointMode.Pipe);
        Scribe_Values.Look(ref tcpHost, "tcpHost", ServerEndpoint.DefaultTcpHost);
        Scribe_Values.Look(ref tcpPort, "tcpPort", ServerEndpoint.DefaultTcpPort);
        tcpHost ??= ServerEndpoint.DefaultTcpHost;
    }

    public enum EndpointMode
    {
        Pipe,
        Tcp,
    }

    public enum ModelSize
    {
        MINI,
        SMALL,
        MEDIUM,
        LARGE,
        CUSTOM,
    }

    public static readonly IReadOnlyList<ModelSize> ModelSizeOrder =
    [
        ModelSize.LARGE,
        ModelSize.MEDIUM,
        ModelSize.SMALL,
        ModelSize.MINI,
        ModelSize.CUSTOM,
    ];
}
