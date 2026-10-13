using UnityEngine;
using Verse;

namespace AICore;

// What the welcome dialog hands back: the switch, the update preference and the tier to install.
public sealed record FirstRunResult(bool Enabled, bool AutoUpdate, AICoreSettings.ModelSize ModelSize);

// The welcome dialog's state, free of any UI type. A saved tier this machine cannot run falls back to MINI.
public sealed class FirstRunChoices
{
    private readonly AICoreSettings.ModelSize savedModelSize;

    public FirstRunChoices(bool autoUpdate, AICoreSettings.ModelSize modelSize, IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> availableTiers)
    {
        ArgumentNullException.ThrowIfNull(availableTiers);
        AutoUpdate = autoUpdate;
        savedModelSize = modelSize;
        AvailableTiers = availableTiers;
        ModelSize = availableTiers.ContainsKey(modelSize) ? modelSize : AICoreSettings.ModelSize.MINI;
    }

    public bool AutoUpdate { get; set; }
    public AICoreSettings.ModelSize ModelSize { get; set; }
    public IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> AvailableTiers { get; }

    public FirstRunResult Enable() => new(true, AutoUpdate, ModelSize);

    // Dismissing turns automatic checks off and leaves the saved tier alone, so nothing downloads until the player asks.
    public FirstRunResult Dismiss() => new(false, false, savedModelSize);
}

// About/WelcomeBanner.jpg, downsampled once to the width the dialog draws it at.
[StaticConstructorOnStartup]
public static class WelcomeBanner
{
    private static Texture2D? texture;

    public static Texture2D? Get(int targetWidth)
    {
        if (texture != null) return texture;
        if (AICoreMod.Instance is not { } mod) return null;

        var path = Path.Combine(Directory.GetParent(mod.Content.ModMetaData.PreviewImagePath)!.FullName, "WelcomeBanner.jpg");
        if (!File.Exists(path))
        {
            LogTool.Error("Banner image not found at: " + path);
            return null;
        }

        using Texture2D full = new(1, 1);
        if (!full.LoadImage(File.ReadAllBytes(path))) return null;
        texture = LanczosResize.DownsampleImage(full, (double)full.width / targetWidth);
        return texture;
    }
}

// Shown once per launch while the runtime install is incomplete. Continue installs with the chosen tier;
// Cancel leaves the mod off until the player presses Install on the settings page.
public sealed class Welcome : Notice
{
    private readonly AICoreSettings settings;
    private readonly RuntimeSupervisor runtime;
    private readonly FirstRunChoices choices;
    private readonly string body = "RWAI_Welcome".Translate();
    private Texture2D? banner;

    public Welcome(AICoreSettings settings, RuntimeSupervisor runtime)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        this.settings = settings;
        this.runtime = runtime;
        choices = new FirstRunChoices(settings.AutoUpdateCheck, settings.ActiveModelSize, ModelTiers.AvailableNow());
        Buttons = [new NoticeButton("RWAI_Continue".Translate(), Enable), new NoticeButton("RWAI_Cancel".Translate(), Dismiss)];
    }

    private static bool offered;

    // Called from the first main-menu frame: the window stack does not exist yet when the mods'
    // post-load callbacks run (the UI root is created by a later "InitializingInterface" long event).
    public static void ShowIfNeeded(AICoreSettings settings, RuntimeSupervisor runtime)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        if (offered) return;
        offered = true;
        if (runtime.IsInstalled(settings.ActiveModelSize)) return;
        Find.WindowStack.Add(new Welcome(settings, runtime));
    }

    public override Vector2 InitialSize => new(540f, 630f);
    protected override Texture2D? Header => banner;
    protected override float HeaderBleed => Margin;
    protected override string Body => body;
    protected override float ExtraContentHeight => 60f;
    protected override IReadOnlyList<NoticeButton> Buttons { get; }
    protected override NoticeButton? CancelButton => Buttons[^1];

    public override void PreOpen()
    {
        base.PreOpen();
        banner ??= WelcomeBanner.Get(Mathf.FloorToInt(InitialSize.x));
    }

    protected override void DoExtraContents(Rect rect)
    {
        Listing_Standard listing = new();
        listing.Begin(rect);

        var autoUpdate = choices.AutoUpdate;
        listing.CheckboxLabeled("RWAI_AutoUpdate".Translate(), ref autoUpdate);
        choices.AutoUpdate = autoUpdate;

        listing.Gap(4);
        ModelSizePicker.Draw(listing, choices.AvailableTiers, choices.ModelSize, size => choices.ModelSize = size);

        listing.End();
    }

    private void Enable()
    {
        var result = choices.Enable();
        settings.ApplyFirstRun(result);
        runtime.Enable(result.ModelSize, result.AutoUpdate);
    }

    private void Dismiss()
    {
        settings.ApplyFirstRun(choices.Dismiss());
        runtime.Disable();
    }
}
