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
                    JobClient.UpdateRunningState(Settings.Enabled);
                    ServerManager.UpdateRunningState(Settings.Enabled);
                }
            }
        });

        Application.wantsToQuit += () =>
        {
            BootstrapTool.UpdateRunningState(false);
            JobClient.UpdateRunningState(false);
            ServerManager.UpdateRunningState(false);
            return true;
        };
    }

    public override void DoSettingsWindowContents(Rect inRect) =>
        Settings!.DoWindowContents(inRect);

    public override string SettingsCategory() => "RimWorldAI";
}
