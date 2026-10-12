using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AICore;

// Game-thread dispatcher. Work queued here runs on the next UIRootUpdate (see GenerallTimeUpdates_Patch).
public static class Main
{
    private static readonly ConcurrentQueue<Action> actions = new();

    public static Task Perform(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (UnityData.IsInMainThread)
        {
            action();
            return Task.CompletedTask;
        }

        TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        actions.Enqueue(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public static Task<T> Perform<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (UnityData.IsInMainThread)
            return Task.FromResult(action());

        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        actions.Enqueue(() =>
        {
            try
            {
                tcs.SetResult(action());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    internal static void Drain()
    {
        while (actions.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogTool.Error($"Queued game-thread action failed: {ex}");
            }
        }
    }
}

public class AICoreMod : Mod
{
    public static Mod? self;
    public static AICoreSettings? Settings;
    public static readonly ReadOnlyCollection<string> expansionList = new(["RimWorldAI Core", "RimWorldAI Items"]);
    public static CancellationTokenSource onQuit = new();
    public static ServerManager Server => _lazyServerManager.Value;
    public static JobClient Client => _lazyClient.Value;
    private static readonly Lazy<JobClient> _lazyClient = new(() => JobClient.Instance);
    private static readonly Lazy<ServerManager> _lazyServerManager =
        new(() => ServerManager.Instance);

    public AICoreMod(ModContentPack content)
        : base(content)
    {
#if DEBUG
        LogTool.Debug("AICoreMod: Constructor called");
#endif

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
            onQuit.Cancel();
            BootstrapTool.UpdateRunningState(false);
            JobClient.UpdateRunningState(false);
            ServerManager.UpdateRunningState(false);
            return true;
        };
    }

    public static bool Running => !onQuit.IsCancellationRequested;

    public override void DoSettingsWindowContents(Rect inRect) =>
        Settings!.DoWindowContents(inRect);

    public override string SettingsCategory() => "RimWorldAI";
}
