using System.Globalization;
using AICore.Diagnostics;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// What AICore hands the feed in a Debug build: the feed itself (the ring), the Jobs board over the client's
// monitor, the export's header sections and folder, and the dev actions. The feed names none of these; a Release
// build compiles none of this and never enables the feed.
public static class DevFeedRegistration
{
    public const string LogsFolder = "logs";

    private static readonly List<IDisposable> registrations = [];

    // RWAI/logs/, where the export and the dev actions' dumps go.
    public static string LogsDirectory => Path.Combine(AICoreMod.Layout?.Root ?? Path.GetTempPath(), LogsFolder);

    // Enables the feed first thing, so every record from the constructor on is captured.
    public static void Enable() => _ = DevLog.Enable();

    public static void Install(Action forgetNotices)
    {
        if (registrations.Count > 0) return;
        AICoreMod.Client.Monitor.HistoryLimit = JobMonitor.DefaultHistoryLimit;
        registrations.Add(DevLog.RegisterBoard("Jobs",
            () => JobBoardRows.ToDevBoard(AICoreMod.Client.Monitor.Board, DateTime.UtcNow, AICoreMod.Runtime?.Snapshot.Status == ServerStatus.Online),
            id =>
            {
                if (uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var jobId)) AICoreMod.Client.Cancel(jobId);
            }));
        registrations.Add(DevLog.RegisterBundleSection("RWAI Core", Versions));
        registrations.Add(DevLog.RegisterBundleSection("Runtime", RuntimeLines));
        registrations.Add(DevLog.RegisterExportFolder(() => LogsDirectory));
        DevActionsRegistration.Install(forgetNotices);
    }

    private static IEnumerable<string> Versions() =>
    [
        $"RWAI Core {AICoreMod.Instance?.Content.ModMetaData.ModVersion ?? "?"}, RimWorld {VersionControl.CurrentVersionStringWithRev}, {Current.ProgramState}",
        $"OS {SystemInfo.operatingSystem}",
    ];

    private static IEnumerable<string> RuntimeLines()
    {
        var snapshot = AICoreMod.Runtime?.Snapshot;
        var settings = AICoreMod.Settings;
        var board = AICoreMod.Client.Monitor.Board;
        return
        [
            $"{snapshot?.State.ToString() ?? "?"} ({snapshot?.Text ?? "?"}), tier {settings?.ActiveModelSize.ToString() ?? "?"}, provider {settings?.Provider.ToString() ?? "?"}, VRAM {AICoreMod.VramMb.ToString(CultureInfo.InvariantCulture)} MB",
            $"Jobs: {board.Queued.Count.ToString(CultureInfo.InvariantCulture)} queued, {board.InFlight.Count.ToString(CultureInfo.InvariantCulture)} in flight (at most {AICoreMod.Client.MaxConcurrentJobs.ToString(CultureInfo.InvariantCulture)}), {(AICoreMod.Hosts?.Active is { } active ? active.Name + (active.Status.Ready ? " ready" : " not ready") : "no provider")}",
        ];
    }
}
