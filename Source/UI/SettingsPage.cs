using UnityEngine;
using Verse;

namespace AICore;

// The mod's settings page. Drawn inside whichever window hosts mod settings (Dialog_Options or
// Dialog_ModSettings), so it is a page object rather than a Window. Holds the UI-only state and drives
// the bootstrap and server managers from its buttons; the settings object stays pure data.
public sealed class SettingsPage(AICoreSettings settings)
{
    private readonly IReadOnlyDictionary<AICoreSettings.ModelSize, (string name, int vramMb)> tiers = ModelTiers.AvailableNow();
    private readonly ExpansionModList expansions = new(AICoreMod.expansionList);

    public void Draw(Rect inRect)
    {
        Rect settingsRect = new(inRect.x, inRect.y, inRect.width, inRect.height / 3);
        Rect modsRect = new(inRect.x, settingsRect.yMax, inRect.width, inRect.height * 2 / 3);

        DrawSettings(settingsRect);
        expansions.Draw(modsRect);
    }

    private void DrawSettings(Rect rect)
    {
        Listing_Standard listing = new();
        listing.Begin(rect);

        var autoUpdate = settings.AutoUpdateCheck;
        listing.CheckboxLabeled("RWAI_AutoUpdate".Translate(), ref autoUpdate);
        settings.AutoUpdateCheck = autoUpdate;

        listing.Gap(4);

        ModelSizePicker.Draw(listing, tiers, settings.ActiveModelSize, size =>
        {
            settings.ActiveModelSize = size;
            settings.Write();
        });

        listing.Gap(48f);
        DrawServerControls(new Rect(0f, 64f, rect.xMax, listing.CurHeight));
        listing.Gap(16f);

        _ = listing.Label("RWAI_Reset".Translate());
        GUI.color = Color.red;
        if (listing.ButtonText("RESET"))
        {
            // BootstrapTool will automatically shut down client and server
            BootstrapTool.Reset();
        }
        GUI.color = Color.white;

        listing.End();
    }

    // Status text on the left, then the buttons. Without a complete install there is nothing to start,
    // update or restart, so the row offers Install (and Stop, to cancel a download) instead.
    private void DrawServerControls(Rect rect)
    {
        Listing_Standard row = new();
        row.Begin(rect);

        var statusWidth = rect.width / 2;
        row.ColumnWidth = statusWidth;
        _ = row.Label(UpdateServerStatus.Current.Text);

        var buttonWidth = ((rect.width - statusWidth) / 4) - 17f;
        if (BootstrapTool.IsConfigured)
        {
            Button(row, buttonWidth, "Update", Update);
            Button(row, buttonWidth, "Start", Start);
            Button(row, buttonWidth, "Stop", Stop);
            Button(row, buttonWidth, "Restart", Restart);
        }
        else
        {
            Button(row, buttonWidth, "Install", Install);
            Button(row, buttonWidth, "Stop", Stop);
        }

        row.End();
    }

    private static void Button(Listing_Standard row, float width, string label, Action action)
    {
        row.NewColumn();
        row.ColumnWidth = width;
        if (row.ButtonText(label)) action();
    }

    // The bootstrap stops the server itself and starts it again when done.
    private static void Update() => BootstrapTool.UpdateRunningState(true);

    private void Install()
    {
        settings.Enabled = true;
        settings.Write();
        BootstrapTool.UpdateRunningState(true);
    }

    // Start never runs the update check; the Update button does that. With the install incomplete
    // (after an error, or files removed since startup) the only way to a running server is a bootstrap.
    private void Start()
    {
        settings.Enabled = true;
        settings.Write();
        if (BootstrapTool.IsConfigured) ServerManager.UpdateRunningState(true);
        else BootstrapTool.UpdateRunningState(true);
    }

    private void Stop()
    {
        settings.Enabled = false;
        settings.Write();
        BootstrapTool.UpdateRunningState(false);
        ServerManager.UpdateRunningState(false);
    }

    private void Restart()
    {
        Stop();
        Start();
    }
}
