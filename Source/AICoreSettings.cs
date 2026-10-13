using Verse;

namespace AICore;

public class AICoreSettings : ModSettings
{
    private bool enabled;
    private bool autoUpdateCheck;
    private ModelSize activeModelSize;

    // The user's switch. Starting and stopping the managers is the job of the page or dialog that flips it.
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

    public bool IsConfigured => Enabled && BootstrapTool.IsConfigured;

    // The welcome dialog's answer. Continue installs right away, whether or not Enabled changed.
    public void ApplyFirstRun(FirstRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        enabled = result.Enabled;
        autoUpdateCheck = result.AutoUpdate;
        activeModelSize = result.ModelSize;
        Write();
        BootstrapTool.UpdateRunningState(result.Enabled);
    }

    public override void ExposeData()
    {
        base.ExposeData();

        Scribe_Values.Look(ref enabled, "enabled", false);
        Scribe_Values.Look(ref autoUpdateCheck, "autoUpdateCheck", false);
        Scribe_Values.Look(ref activeModelSize, "activeModelSize", ModelSize.MINI);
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
