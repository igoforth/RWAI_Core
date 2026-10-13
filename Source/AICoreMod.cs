using System.Collections.ObjectModel;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AICore;

public class AICoreMod : Mod
{
    public static Mod? self;
    public static AICoreSettings? Settings;
    public static readonly ReadOnlyCollection<string> expansionList = new(["RimWorldAI Core", "RimWorldAI Items"]);
    public static JobClient Client => JobClient.Instance;
    private SettingsPage? settingsPage;

    public AICoreMod(ModContentPack content)
        : base(content)
    {
        LogTool.Debug("AICoreMod: Constructor called");

        self = this;

        // Hardware detection and install check; must precede Settings, whose constructor reads VRAM.
        BootstrapTool.Init();

        Settings = GetSettings<AICoreSettings>();

        Harmony harmony = new("net.trojan.rimworld.mod.AICore");
        harmony.PatchAll();

        LongEventHandler.ExecuteWhenFinished(() =>
        {
            // Settings.IsConfigured is Enabled && BootstrapTool.IsConfigured: the user has been through
            // the welcome dialog and every runtime file is present.
            if (Settings.IsConfigured)
            {
                // The update check starts the server and client itself once it finishes,
                // so only start them directly when no check is running.
                if (Settings.AutoUpdateCheck)
                {
                    BootstrapTool.UpdateRunningState(Settings.AutoUpdateCheck);
                }
                else
                {
                    ServerManager.UpdateRunningState(Settings.Enabled);
                }
            }
        });

        Application.wantsToQuit += () =>
        {
            BootstrapTool.UpdateRunningState(false);
            ServerManager.StopAndWait(TimeSpan.FromSeconds(4));
            return true;
        };
    }

    public override void DoSettingsWindowContents(Rect inRect) =>
        (settingsPage ??= new SettingsPage(Settings!)).Draw(inRect);

    public override string SettingsCategory() => "RimWorldAI";
}
