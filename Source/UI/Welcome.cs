using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// What the welcome dialog hands back: the switch, the update preference, where answers come from and the tier to
// install for this computer.
public sealed record FirstRunResult(bool Enabled, bool AutoUpdate, ModelProvider Provider, ModelSize ModelSize);

// The welcome dialog's state, free of any UI type: where answers come from, the tier for this computer and the
// update preference. A saved tier this machine cannot run falls back to MINI.
public sealed class FirstRunChoices
{
    private readonly ModelProvider savedProvider;
    private readonly ModelSize savedModelSize;

    public FirstRunChoices(bool autoUpdate, ModelProvider provider, ModelSize modelSize, IReadOnlyDictionary<ModelSize, (string name, int vramMb)> availableTiers)
    {
        ArgumentNullException.ThrowIfNull(availableTiers);
        AutoUpdate = autoUpdate;
        savedProvider = provider;
        savedModelSize = modelSize;
        Provider = provider;
        AvailableTiers = availableTiers;
        ModelSize = availableTiers.ContainsKey(modelSize) ? modelSize : ModelSize.MINI;
    }

    public ModelProvider Provider { get; set; }
    public bool AutoUpdate { get; set; }
    public ModelSize ModelSize { get; set; }
    public IReadOnlyDictionary<ModelSize, (string name, int vramMb)> AvailableTiers { get; }

    // This computer is the recommendation when the GPU can take the small tier or better; otherwise ChatGPT is
    // the way to good answers without a strong GPU (which is not a recommendation to buy a plan).
    public static ModelProvider RecommendedFor(IReadOnlyDictionary<ModelSize, (string name, int vramMb)> availableTiers)
    {
        ArgumentNullException.ThrowIfNull(availableTiers);
        return availableTiers.ContainsKey(ModelSize.SMALL) ? ModelProvider.Local : ModelProvider.ChatGpt;
    }

    public ModelProvider Recommended => RecommendedFor(AvailableTiers);

    // What choosing a provider downloads, as the catalog estimates it: the runtime files, plus the chosen tier's
    // model for this computer or Claude Code's release (installed only when no copy runs, which the welcome cannot
    // know before the server is up). Nothing is asked of any server before the player presses Continue, so this is an
    // estimate shown as one (DownloadSize.Estimate); the real sizes come with the download itself.
    public long DownloadBytes(ModelProvider provider) =>
        RuntimeCatalog.DownloadBytes(provider == ModelProvider.Local ? ModelSize : null) + (provider == ModelProvider.ClaudeCode ? RuntimeCatalog.ClaudeCodeExpectedBytes : 0L);

    public FirstRunResult Enable() => new(true, AutoUpdate, Provider, ModelSize);

    // Dismissing turns automatic checks off and leaves the saved choices alone, so nothing downloads until the player asks.
    public FirstRunResult Dismiss() => new(false, false, savedProvider, savedModelSize);
}

// One provider's row: the radio line (the circle at Radio's left, the title after it, the tag after the title,
// the download size at the right edge), the description under it, and the tier picker's slot under that when
// the row carries it (Rect.zero otherwise).
public sealed record WelcomeRow(Rect Radio, Rect Title, Rect Tag, Rect Size, Rect Description, Rect Picker);

// Where the welcome's choices go inside the notice's extra slot, with no drawing: one row per provider, the tier
// picker's slot inside the first row while that row is chosen, and the auto-update checkbox at the bottom.
public sealed record WelcomeLayout(IReadOnlyList<WelcomeRow> Rows, Rect Checkbox)
{
    public const float RowHeight = 24f;
    public const float DescriptionHeight = 44f;
    public const float PickerHeight = 30f;
    public const float RowGap = 8f;
    public const float CheckboxHeight = 24f;
    public const float Indent = 28f;
    public const float SizeWidth = 120f;
    public const float TagGap = 8f;

    public static float Height(int rows, bool pickerShown) =>
        (rows * (RowHeight + DescriptionHeight + RowGap)) + (pickerShown ? PickerHeight + RowGap : 0f) + CheckboxHeight;

    public static WelcomeLayout Compute(Rect extra, IReadOnlyList<string> titles, bool pickerInFirstRow, Func<string, float> measure)
    {
        ArgumentNullException.ThrowIfNull(titles);
        ArgumentNullException.ThrowIfNull(measure);
        var y = extra.y;
        List<WelcomeRow> rows = [];
        for (var i = 0; i < titles.Count; i++)
        {
            Rect radio = new(extra.x, y, extra.width - SizeWidth, RowHeight);
            Rect title = new(extra.x + Indent, y, radio.width - Indent, RowHeight);
            var tagX = title.x + measure(titles[i]) + TagGap;
            Rect tag = new(tagX, y, Math.Max(0f, radio.xMax - tagX), RowHeight);
            Rect size = new(extra.xMax - SizeWidth, y, SizeWidth, RowHeight);
            y += RowHeight;
            Rect description = new(extra.x + Indent, y, extra.width - Indent, DescriptionHeight);
            y += DescriptionHeight;
            var picker = Rect.zero;
            if (i == 0 && pickerInFirstRow)
            {
                picker = new Rect(extra.x + Indent, y, extra.width - Indent, PickerHeight);
                y += PickerHeight + RowGap;
            }
            y += RowGap;
            rows.Add(new WelcomeRow(radio, title, tag, size, description, picker));
        }
        return new WelcomeLayout(rows, new Rect(extra.x, y, extra.width, CheckboxHeight));
    }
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

// Shown once per launch while the runtime install is incomplete (for a hosted provider: the runtime files). One
// decision, where answers come from, as three rows; Continue installs for the choice and chains into its next
// step (the consent notice and the sign-in for ChatGPT, the Runtime card for a server the player runs), Cancel
// leaves the mod off until the player presses Install on the settings page.
public sealed class Welcome : Notice
{
    private static readonly Color TagColor = new(0.55f, 0.85f, 0.55f);
    private readonly AICoreSettings settings;
    private readonly RuntimeSupervisor runtime;
    private readonly ChatGptAccount account;
    private readonly FirstRunChoices choices;
    private readonly string body = "RWAI_WelcomeIntro".Translate();
    private Texture2D? banner;

    public Welcome(AICoreSettings settings, RuntimeSupervisor runtime, ChatGptAccount account)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(account);
        this.settings = settings;
        this.runtime = runtime;
        this.account = account;
        choices = new FirstRunChoices(settings.AutoUpdateCheck, settings.Provider, settings.ActiveModelSize, ModelTiers.Available(AICoreMod.VramMb));
    }

    private static bool offered;

    // Called from the first main-menu frame: the window stack does not exist yet when the mods'
    // post-load callbacks run (the UI root is created by a later "InitializingInterface" long event).
    public static void ShowIfNeeded(AICoreSettings settings, RuntimeSupervisor runtime, ChatGptAccount account)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        if (offered) return;
        offered = true;
        if (runtime.IsInstalled(settings.ActiveModelSize)) return;
        Find.WindowStack.Add(new Welcome(settings, runtime, account));
    }

    public override Vector2 InitialSize => new(560f, 610f);
    protected override Texture2D? Header => banner;
    protected override float HeaderBleed => Margin;
    protected override string Body => body;
    protected override float ExtraContentHeight => WelcomeLayout.Height(ModelProviders.Offered.Count, PickerShown);

    // Continue takes OpenAI's label while ChatGPT is the choice.
    protected override IReadOnlyList<NoticeButton> Buttons =>
    [
        new NoticeButton(ProviderNotice.ContinueLabel(choices.Provider), Continue),
        new NoticeButton("RWAI_Cancel".Translate(), Dismiss),
    ];

    protected override NoticeButton? CancelButton => Buttons[^1];

    private bool PickerShown => choices.Provider == ModelProvider.Local;

    public override void PreOpen()
    {
        base.PreOpen();
        banner ??= WelcomeBanner.Get(Mathf.FloorToInt(InitialSize.x));
    }

    protected override void DoExtraContents(Rect rect)
    {
        var providers = ModelProviders.Offered;
        var titles = providers.Select(ProviderNotice.ProviderName).ToList();
        var layout = WelcomeLayout.Compute(rect, titles, PickerShown, label => Text.CalcSize(label).x);
        for (var i = 0; i < providers.Count; i++) DrawRow(layout.Rows[i], providers[i], titles[i]);

        var autoUpdate = choices.AutoUpdate;
        Widgets.CheckboxLabeled(layout.Checkbox, "RWAI_AutoUpdate".Translate(), ref autoUpdate);
        choices.AutoUpdate = autoUpdate;
    }

    private void DrawRow(WelcomeRow row, ModelProvider provider, string title)
    {
        var chosen = choices.Provider == provider;
        var radioY = row.Radio.y + ((row.Radio.height - 24f) / 2f);
        if (Widgets.RadioButton(row.Radio.x, radioY, chosen) || Widgets.ButtonInvisible(row.Title)) choices.Provider = provider;

        var anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(row.Title, title);
        if (choices.Recommended == provider)
        {
            GUI.color = TagColor;
            Widgets.Label(row.Tag, (provider == ModelProvider.Local ? "RWAI_WelcomeRecommended" : "RWAI_WelcomeNoGpu").Translate());
        }
        GUI.color = ColoredText.SubtleGrayColor;
        Text.Anchor = TextAnchor.MiddleRight;
        Widgets.Label(row.Size, "RWAI_WelcomeDownload".Translate(DownloadSize.Estimate(choices.DownloadBytes(provider))));
        Text.Anchor = TextAnchor.UpperLeft;
        Widgets.Label(row.Description, Description(provider));
        GUI.color = Color.white;
        Text.Anchor = anchor;

        if (row.Picker.height <= 0f) return;
        Listing_Standard listing = new();
        listing.Begin(row.Picker);
        ModelSizePicker.Draw(listing, choices.AvailableTiers, choices.ModelSize, size => choices.ModelSize = size);
        listing.End();
    }

    private static string Description(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "RWAI_WelcomeChatGpt".Translate(),
        ModelProvider.ClaudeCode => "RWAI_WelcomeClaude".Translate(),
        ModelProvider.CustomServer => "RWAI_WelcomeCustom".Translate(),
        _ => "RWAI_WelcomeLocal".Translate(),
    };

    // The install starts for the choice and the welcome closes; the chip and the settings page show the rest.
    private void Continue()
    {
        var result = choices.Enable();
        settings.ApplyFirstRun(result);
        runtime.ForgetInstalled();
        runtime.Enable(result.ModelSize, result.AutoUpdate);
        switch (result.Provider)
        {
            case ModelProvider.ChatGpt:
                // the same path the accounts strip runs: the notice once per version, then the sign-in waits for the server
                if (ProviderNotice.Needed(settings)) ProviderNotice.Show(ModelProvider.ChatGpt, settings, account.RequestSignIn);
                else account.RequestSignIn();
                break;
            case ModelProvider.ClaudeCode when AICoreMod.ClaudeCodeAccount is { } claude:
                // the strip's path: the notice once per version, then the install (when no copy runs) and the sign-in
                // wait for the Claude Code server
                if (ProviderNotice.Needed(settings)) ProviderNotice.Show(ModelProvider.ClaudeCode, settings, claude.RequestSetup);
                else claude.RequestSetup();
                break;
            case ModelProvider.CustomServer:
                AICoreMod.OpenRuntimeCard();
                break;
            default:
                break;
        }
    }

    private void Dismiss()
    {
        settings.ApplyFirstRun(choices.Dismiss());
        runtime.Disable();
    }
}
