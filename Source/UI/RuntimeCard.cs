using System.Globalization;
using UnityEngine;
using Verse;

namespace AICore;

// Core's own card. On the shelf it shows the server version and the update preference; behind it sit the
// knobs the player rarely touches: automatic updates, the tier, where the files are, the update check and
// the reset. The day-to-day actions stay in the status bar.
public sealed class RuntimeCardPage(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install, RuntimeCommands commands) : SettingsCardPage
{
    private const float ButtonWidth = 180f;
    private const float ButtonHeight = 30f;
    private static readonly Color DestructiveColor = new(1f, 0.3f, 0.35f);
    private const string UsagePage = "https://chatgpt.com/settings/usage";
    private readonly IReadOnlyDictionary<ModelSize, (string name, int vramMb)> tiers = ModelTiers.Available(AICoreMod.VramMb);
    private readonly ChatGptAccount account = AICoreMod.ChatGptAccount ?? new(() => AICoreMod.Server?.Transport);
    private readonly CustomServerSetup setup = AICoreMod.CustomServerSetup ?? new(() => AICoreMod.Server?.Transport);
    // What the key field shows: one mark per typed character; the key itself stays in the setup
    private string keyMask = "";
    // The directory walk is done once per runtime state while the page is open.
    private (RuntimeState State, long Bytes)? files;
    // Last frame's content height and the scroll position, for the page's scroll view.
    private float contentHeight;
    private Vector2 pageScroll;

    public static SettingsCard Card(ModContentPack content, AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install, RuntimeCommands commands)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(runtime);
        return new SettingsCard(
            "RWAI_RuntimeCard".Translate(),
            () => SettingsCardBanner.Load(content),
            () => StatusLine(settings, runtime, install),
            new RuntimeCardPage(settings, runtime, install, commands),
            SettingsCards.RuntimeOrder,
            null, // the server's state is the status bar's job; the card carries only what it configures
            content.ModMetaData.Description);
    }

    public static string StatusLine(AICoreSettings settings, RuntimeSupervisor runtime, RuntimeInstall install)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(install);
        if (!runtime.IsInstalled(settings.ActiveModelSize)) return "RWAI_RuntimeNotInstalled".Translate();
        if (settings.Provider == ModelProvider.ChatGpt)
        {
            var status = AICoreMod.Server?.Transport?.Provider;
            var who = status is { Account.Length: > 0 } ? status.Account : "RWAI_ProviderNotSignedIn".Translate().ToString();
            return "RWAI_RuntimeStatusChatGpt".Translate(who);
        }
        if (settings.Provider == ModelProvider.CustomServer)
        {
            var status = AICoreMod.Server?.Transport?.Provider;
            var where = status is { Account.Length: > 0 } ? status.Account : "RWAI_ProviderNoAddress".Translate().ToString();
            return "RWAI_RuntimeStatusCustom".Translate(where);
        }
        var updates = (settings.AutoUpdateCheck ? "RWAI_AutoUpdateOn" : "RWAI_AutoUpdateOff").Translate();
        return "RWAI_RuntimeStatus".Translate(VersionLabel(install), updates);
    }

    // The installed server's version, marked when it is a test version.
    public static string VersionLabel(RuntimeInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return install.IsPrerelease ? install.ServerVersion + " " + "RWAI_TestVersion".Translate() : install.ServerVersion;
    }

    public override void Draw(Rect inRect)
    {
        // the page can outgrow the host: it draws into a view as tall as last frame's content, with the scrollbar
        // only when that exceeds the viewport (the wheel scrolls either way)
        var needsBar = contentHeight > inRect.height;
        Rect view = new(0f, 0f, inRect.width - (needsBar ? 16f : 0f), Math.Max(inRect.height, contentHeight));
        Widgets.BeginScrollView(inRect, ref pageScroll, view, showScrollbars: needsBar);
        Listing_Standard listing = new();
        listing.Begin(view);

        var autoUpdate = settings.AutoUpdateCheck;
        var autoUpdateLabel = "RWAI_AutoUpdate".Translate();
        InfoNotice.CheckboxWithInfo(listing, autoUpdateLabel, ref autoUpdate, autoUpdateLabel, "RWAI_AutoUpdateInfo".Translate());
        settings.AutoUpdateCheck = autoUpdate;

        var prereleases = settings.IncludePrereleases;
        var prereleasesLabel = "RWAI_IncludePrereleases".Translate();
        InfoNotice.CheckboxWithInfo(listing, prereleasesLabel, ref prereleases, prereleasesLabel, "RWAI_IncludePrereleasesInfo".Translate());
        settings.IncludePrereleases = prereleases;

        var includeSnapshot = settings.IncludeSnapshotInSaves;
        var snapshotLabel = "RWAI_IncludeSnapshot".Translate();
        InfoNotice.CheckboxWithInfo(listing, snapshotLabel, ref includeSnapshot, snapshotLabel, "RWAI_IncludeSnapshotInfo".Translate());
        settings.IncludeSnapshotInSaves = includeSnapshot;

        var recordEvents = settings.RecordEvents;
        var recordLabel = "RWAI_RecordEvents".Translate();
        InfoNotice.CheckboxWithInfo(listing, recordLabel, ref recordEvents, recordLabel, "RWAI_RecordEventsInfo".Translate());
        settings.RecordEvents = recordEvents;

        listing.Gap(4f);
        DrawProvider(listing);

        if (settings.Provider == ModelProvider.Local)
        {
            listing.Gap(4f);
            var sizeLabel = "RWAI_ModelSize".Translate();
            Rect sizeRow = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
            InfoNotice.ButtonAtRowEnd(sizeRow, sizeLabel, "RWAI_ModelSizeInfo".Translate());
            ModelSizePicker.Draw(listing, tiers, settings.ActiveModelSize, commands.ChangeTier);

            listing.Gap(12f);
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label(FilesLine());
            GUI.color = Color.white;
        }
        else if (settings.Provider == ModelProvider.CustomServer)
        {
            DrawCustom(listing);
        }
        else
        {
            DrawChatGpt(listing);
        }

        listing.Gap(12f);
        var installed = runtime.IsInstalled(settings.ActiveModelSize);
        var canUpdate = RuntimeActions.For(runtime.State, installed).Overflow.Contains(RuntimeAction.Update);
        if (Button(listing, RuntimeCommands.Label(RuntimeAction.Update), canUpdate)) commands.Run(RuntimeAction.Update);

        if (Prefs.DevMode)
        {
            listing.GapLine();
            _ = listing.Label("Diagnostics");
            listing.Gap(4f);
            if (Button(listing, "Open diagnostics feed", active: true)) DevLogWindow.Toggle();
        }

        listing.GapLine();
        _ = listing.Label("RWAI_Reset".Translate());
        listing.Gap(4f);
        GUI.color = DestructiveColor;
        var reset = Button(listing, RuntimeCommands.Label(RuntimeAction.Reset), active: true);
        GUI.color = Color.white;
        if (reset) commands.Run(RuntimeAction.Reset);

        contentHeight = listing.CurHeight + 8f;
        listing.End();
        Widgets.EndScrollView();
    }

    public override void Write() => settings.Write();

    public override void Closed()
    {
        files = null;
        account.Forget();
        setup.Forget();
        keyMask = "";
    }

    // Where the answers come from. A hosted choice shows the notice first, once per notice version; the change
    // itself goes through RuntimeCommands so a running server restarts on it.
    private void DrawProvider(Listing_Standard listing)
    {
        var label = "RWAI_Provider".Translate();
        if (!PickerRow(listing, label, ProviderNotice.ProviderName(settings.Provider), "RWAI_ProviderInfo".Translate())) return;
        var options = ModelProviders.Offered
            .Select(provider => new FloatMenuOption(ProviderNotice.ProviderName(provider), () => ChooseProvider(provider)))
            .ToList();
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private void ChooseProvider(ModelProvider provider)
    {
        if (provider != ModelProvider.Local && ProviderNotice.Needed(settings))
        {
            ProviderNotice.Show(provider, settings, () => commands.ChangeProvider(provider, settings.ProviderModel));
            return;
        }
        commands.ChangeProvider(provider, settings.ProviderModel);
    }

    // The ChatGPT account: sign in, the model, the plan's state, sign out, and whether the plan may be used while
    // the player plays. Everything here reads the status the heartbeat brought; nothing blocks the frame.
    private void DrawChatGpt(Listing_Standard listing)
    {
        listing.Gap(4f);
        var status = account.Status;
        if (status is null || AICoreMod.Server?.Transport is null)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label("RWAI_ProviderStartServer".Translate());
            GUI.color = Color.white;
            return;
        }

        if (account.Current is ChatGptAccount.Phase.WaitingForBrowser or ChatGptAccount.Phase.Finishing)
        {
            _ = listing.Label((account.Current == ChatGptAccount.Phase.Finishing ? "RWAI_AccountFinishing" : "RWAI_ProviderWaitingForBrowser").Translate());
            Buttons(listing, [new ButtonSpec("RWAI_Cancel".Translate(), account.CancelSignIn)]);
            return;
        }

        if (status.NeedsLogin)
        {
            _ = listing.Label(status.Account.Length > 0
                ? "RWAI_ProviderPlanNotGranted".Translate(status.Account)
                : "RWAI_ProviderSignIn".Translate());
            Buttons(listing, [new ButtonSpec(ProviderNotice.ContinueLabel(ModelProvider.ChatGpt), StartSignIn, account.Current != ChatGptAccount.Phase.Starting)]);
            DrawAccountError(listing);
            return;
        }

        _ = listing.Label("RWAI_ProviderSignedIn".Translate(status.Account));
        DrawModelPicker(listing, status);

        var allow = settings.AllowBackgroundProviderUse;
        var allowLabel = "RWAI_AllowBackground".Translate();
        InfoNotice.CheckboxWithInfo(listing, allowLabel, ref allow, allowLabel, "RWAI_AllowBackgroundInfo".Translate());
        settings.AllowBackgroundProviderUse = allow;

        GUI.color = ColoredText.SubtleGrayColor;
        _ = listing.Label("RWAI_ProviderUsingPlan".Translate() + " · " + "RWAI_ProviderUsage".Translate(status.Requests, status.TokensIn + status.TokensOut));
        GUI.color = Color.white;
        if (!string.Equals(status.Limit, "ok", StringComparison.Ordinal))
        {
            GUI.color = ColoredText.WarningColor;
            _ = listing.Label("RWAI_ProviderLimitDetail".Translate(status.LimitDetail));
            GUI.color = Color.white;
        }
        Buttons(listing,
        [
            new ButtonSpec("RWAI_ProviderManageUsage".Translate(), () => Application.OpenURL(UsagePage)),
            new ButtonSpec("RWAI_ProviderSignOut".Translate(), account.SignOut),
        ]);
        DrawAccountError(listing);
    }

    private void StartSignIn() => AccountsRow.SignInToChatGpt(settings, commands, runtime, account);

    private void DrawModelPicker(Listing_Standard listing, ProviderStatusWire status)
    {
        var label = "RWAI_ProviderModel".Translate();
        var models = account.Models;
        var shown = DefaultModelLabel(status, models);
        if (!PickerRow(listing, label, shown, "RWAI_ProviderModelInfo".Translate())) return;
        if (models is null || models.Count == 0)
        {
            account.RefreshModels();
            return;
        }
        var options = models
            .Select(model => new FloatMenuOption(model.DisplayName, () => commands.ChangeProvider(ModelProvider.ChatGpt, model.Slug)))
            .ToList();
        Find.WindowStack.Add(new FloatMenu(options));
    }

    // A server the player runs: the address, the key, the model, and Check, which saves the three through the
    // server (the key goes into its owner-only record, never the settings file) and reports what it reached.
    private void DrawCustom(Listing_Standard listing)
    {
        listing.Gap(4f);
        if (AICoreMod.Server?.Transport is null)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label("RWAI_ProviderStartServer".Translate());
            GUI.color = Color.white;
            return;
        }
        setup.LoadOnce();

        var addressLabel = "RWAI_CustomAddress".Translate();
        setup.Address = Widgets.TextField(FieldRow(listing, addressLabel, "RWAI_CustomAddressInfo".Translate()), setup.Address);

        var keyLabel = "RWAI_CustomKey".Translate();
        var keyRect = FieldRow(listing, keyLabel, "RWAI_CustomKeyInfo".Translate());
        var typed = Widgets.TextField(keyRect, keyMask);
        if (!string.Equals(typed, keyMask, StringComparison.Ordinal)) EditKey(typed);
        if (keyMask.Length == 0 && setup.HasKey)
        {
            GUI.color = ColoredText.SubtleGrayColor;
            var hint = new Rect(keyRect.x + 4f, keyRect.y, keyRect.width, keyRect.height);
            Widgets.Label(hint, "RWAI_CustomKeySaved".Translate());
            GUI.color = Color.white;
        }

        var modelLabel = "RWAI_CustomModel".Translate();
        if (setup.Models.Count > 0)
        {
            var shown = setup.Models.FirstOrDefault(m => string.Equals(m.Slug, setup.Model, StringComparison.Ordinal))?.DisplayName ?? setup.Model;
            if (PickerRow(listing, modelLabel, shown, "RWAI_CustomModelInfo".Translate()))
            {
                var options = setup.Models
                    .Select(model => new FloatMenuOption(model.DisplayName, () => { setup.Model = model.Slug; setup.Check(); }))
                    .ToList();
                Find.WindowStack.Add(new FloatMenu(options));
            }
        }
        else
        {
            setup.Model = Widgets.TextField(FieldRow(listing, modelLabel, "RWAI_CustomModelInfo".Translate()), setup.Model);
        }

        var checking = setup.Current == CustomServerSetup.Phase.Checking;
        Buttons(listing, [new ButtonSpec((checking ? "RWAI_CustomChecking" : "RWAI_CustomCheck").Translate(), setup.Check, !checking)]);

        var status = setup.Checked ?? setup.Status;
        if (setup.Error.Length > 0 && (status is null || !status.Ready))
        {
            GUI.color = ColoredText.WarningColor;
            _ = listing.Label("RWAI_CustomCheckFailed".Translate());
            GUI.color = Color.white;
            var technical = setup.Error;
            Buttons(listing, [new ButtonSpec("RWAI_ShowDetails".Translate(), () => ErrorNotice.Show("RWAI_CheckFailedTitle".Translate(), "RWAI_CheckFailedReason".Translate(), technical))]);
        }
        else if (status is { Ready: true })
        {
            GUI.color = ColoredText.SubtleGrayColor;
            _ = listing.Label("RWAI_CustomReachable".Translate(status.Account, setup.Models.Count) + " " + "RWAI_CustomUsage".Translate(status.Requests, status.TokensIn + status.TokensOut));
            GUI.color = Color.white;
        }
        else if (status is { Limit: not "ok" })
        {
            GUI.color = ColoredText.WarningColor;
            _ = listing.Label("RWAI_CustomCheckFailed".Translate());
            GUI.color = Color.white;
            var technical = status.LimitDetail;
            Buttons(listing, [new ButtonSpec("RWAI_ShowDetails".Translate(), () => ErrorNotice.Show("RWAI_CheckFailedTitle".Translate(), "RWAI_CheckFailedReason".Translate(), technical))]);
        }
        if (setup.Checked is { Ready: true } && (settings.Provider != ModelProvider.CustomServer || !string.Equals(settings.ProviderModel, setup.Model, StringComparison.Ordinal)))
            commands.ChangeProvider(ModelProvider.CustomServer, setup.Model);
    }

    // The key field shows one mark per character; what the player adds or removes applies to the key itself.
    private void EditKey(string typed)
    {
        var key = setup.Key ?? "";
        if (typed.StartsWith(keyMask, StringComparison.Ordinal))
            key += typed[keyMask.Length..];
        else if (keyMask.StartsWith(typed, StringComparison.Ordinal) && typed.Length <= key.Length)
            key = key[..typed.Length];
        else
            key = typed;
        setup.Key = key;
        keyMask = new string('*', key.Length);
    }

    // What the picker shows: the picked model's name, or the default with the job that goes elsewhere named, in plain words.
    private string DefaultModelLabel(ProviderStatusWire status, IReadOnlyList<ProviderModelWire>? models)
    {
        string Name(string slug) => models?.FirstOrDefault(m => string.Equals(m.Slug, slug, StringComparison.Ordinal))?.DisplayName ?? slug;
        if (settings.ProviderModel.Length > 0) return Name(settings.ProviderModel);
        if (status.Model.Length == 0) return "RWAI_ProviderModelsLoading".Translate();
        if (status.PreferredModels is { } preferred && preferred.TryGetValue("consolidate", out var memories) && !string.Equals(memories, status.Model, StringComparison.Ordinal))
            return "RWAI_ProviderModelDefaultMemories".Translate(Name(status.Model), Name(memories));
        return "RWAI_ProviderModelDefault".Translate(Name(status.Model));
    }

    private void DrawAccountError(Listing_Standard listing)
    {
        if (account.Current != ChatGptAccount.Phase.Failed || account.Error.Length == 0) return;
        var planNeeded = account.PlanNeeded;
        GUI.color = ColoredText.WarningColor;
        _ = listing.Label((planNeeded ? "RWAI_AccountPlanNeeded" : "RWAI_AccountSignInFailed").Translate());
        GUI.color = Color.white;
        List<ButtonSpec> buttons = [new ButtonSpec("RWAI_ShowDetails".Translate(), () => ChatGptAccount.ShowError(account))];
        if (planNeeded) buttons.Insert(0, new ButtonSpec("RWAI_SeePlans".Translate(), () => Application.OpenURL(ChatGptAccount.PlansPage)));
        Buttons(listing, buttons);
    }

    // A row of buttons sized to their labels, packed to the left of the listing by drawing the row mirrored:
    // the layout packs from the right, so the row rect is as wide as the buttons need.
    private static void Buttons(Listing_Standard listing, IReadOnlyList<ButtonSpec> buttons)
    {
        var probe = ButtonRow.Layout(new Rect(0f, 0f, 10_000f, ButtonHeight), buttons);
        var width = probe.Buttons.Count > 0 ? 10_000f - probe.Buttons[0].x : 0f;
        var row = new Rect(0f, listing.CurHeight, Math.Min(width, listing.ColumnWidth), ButtonHeight);
        _ = ButtonRow.Draw(row, buttons);
        listing.Gap(ButtonHeight + 4f);
    }

    // A labelled row with the field before the info column; returns the field's rect (SettingsRowLayout).
    private static Rect FieldRow(Listing_Standard listing, string label, string body)
    {
        var row = listing.GetRect(30f);
        var layout = SettingsRowLayout.Compute(row, 0.4f, Text.LineHeight);
        var anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(layout.Label, label);
        Text.Anchor = anchor;
        _ = InfoNotice.Button(layout.Info, label, body);
        listing.Gap(listing.verticalSpacing);
        return layout.Control;
    }

    // A labelled picker button before the info column; true when pressed.
    private static bool PickerRow(Listing_Standard listing, string label, string value, string body)
    {
        Rect row = new(0f, listing.CurHeight, listing.ColumnWidth, 30f);
        var full = listing.ColumnWidth;
        listing.ColumnWidth = full - SettingsRowLayout.InfoColumn;
        var pressed = listing.ButtonTextLabeledPct(label, value, 0.8f, TextAnchor.MiddleLeft);
        listing.ColumnWidth = full;
        _ = InfoNotice.Button(SettingsRowLayout.Compute(row, 0f, InfoNotice.IconSize).Info, label, body);
        return pressed;
    }

    private static bool Button(Listing_Standard listing, string label, bool active)
    {
        var pressed = Widgets.ButtonText(new Rect(0f, listing.CurHeight, ButtonWidth, ButtonHeight), label, active: active);
        listing.Gap(ButtonHeight);
        return pressed;
    }

    private string FilesLine()
    {
        var root = install.Layout.Root;
        if (!runtime.IsInstalled(settings.ActiveModelSize)) return "RWAI_RuntimeFilesMissing".Translate(root);

        var state = runtime.State;
        if (files is not { } known || known.State != state)
        {
            known = (state, DirectorySize(root));
            files = known;
        }
        return "RWAI_RuntimeFiles".Translate(VersionLabel(install), Gigabytes(known.Bytes), root);
    }

    private static long DirectorySize(string root)
    {
        try
        {
            return new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogTool.Warning($"Could not measure the runtime directory: {ex.Message}");
            return 0;
        }
    }

    private static string Gigabytes(long bytes) =>
        (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.CurrentCulture) + " GB";
}
