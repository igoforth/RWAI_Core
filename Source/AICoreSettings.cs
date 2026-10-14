using Verse;

namespace AICore;

// Persisted data only. Starting and stopping the runtime is the job of the page or dialog that changes it.
public class AICoreSettings : ModSettings
{
    private bool enabled;
    private bool autoUpdateCheck;
    private ModelSize activeModelSize;
    private bool includeSnapshotInSaves = true;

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
