using System.Globalization;
using AICore.Diagnostics;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// The diagnostic bundle a player attaches to a bug report: the ring's records under a header with the mod and
// game versions, the runtime state and tier, the connection and the OS. Written to RWAI/logs/ on a worker thread
// from a snapshot taken on the game thread, then the folder is opened.
public static class DevLogBundle
{
    public const string Folder = "logs";

    public static void Export(Action<string> written)
    {
        ArgumentNullException.ThrowIfNull(written);
        var header = Header();
        var records = DevLog.Ring.ReadSince(0);
        var directory = Path.Combine(AICoreMod.Layout?.Root ?? Path.GetTempPath(), Folder);
        _ = Task.Run(() =>
        {
            string path;
            try
            {
                path = DevLogExport.Write(directory, DateTime.UtcNow, header, records);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogTool.Error($"Could not write the diagnostic bundle: {ex.Message}");
                return;
            }
            LogTool.Message($"Diagnostic bundle written to {path}");
            _ = GameThread.Perform(() =>
            {
                written(path);
                Application.OpenURL(new Uri(directory).AbsoluteUri);
            });
        });
    }

    public static IReadOnlyList<string> Header()
    {
        var snapshot = AICoreMod.Runtime?.Snapshot;
        var settings = AICoreMod.Settings;
        return
        [
            $"RWAI Core {AICoreMod.Instance?.Content.ModMetaData.ModVersion ?? "?"}, RimWorld {VersionControl.CurrentVersionStringWithRev}",
            $"Exported {DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}Z, game tick {DevLog.Tick.ToString(CultureInfo.InvariantCulture)}, {Current.ProgramState}",
            $"Runtime {snapshot?.State.ToString() ?? "?"} ({snapshot?.Text ?? "?"}), tier {settings?.ActiveModelSize.ToString() ?? "?"}, connection {settings?.Connection.ToString() ?? "?"}, VRAM {AICoreMod.VramMb.ToString(CultureInfo.InvariantCulture)} MB",
            $"Jobs: {AICoreMod.Client.Monitor.Board.Queued.Count.ToString(CultureInfo.InvariantCulture)} queued, {(AICoreMod.Client.Monitor.Board.InFlight is null ? "none" : "one")} in flight, {(AICoreMod.Client.IsConnected ? "connected" : "no connection")}",
            $"OS {SystemInfo.operatingSystem}, ring {DevLog.Ring.Capacity.ToString(CultureInfo.InvariantCulture)} records, {DevLog.Ring.Dropped.ToString(CultureInfo.InvariantCulture)} dropped",
        ];
    }
}
