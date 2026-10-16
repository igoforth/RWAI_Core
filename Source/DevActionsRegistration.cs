using System.Globalization;
using System.Text;
using AICore.Diagnostics;
using AICore.Ledger;
using AICore.Perception;
using AICore.Profiles;
using RimWorld;
using UnityEngine;
using Verse;

namespace AICore;

// AICore's own entries on the Actions tab: what a developer may trigger that the game otherwise does on its own
// schedule. Installed once by AICoreMod after everything the actions reach is built; the settings write for the
// notices comes in as a func so this file reads no settings member itself.
public static class DevActionsRegistration
{
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(2);
    private static readonly List<DevActionHandle> handles = [];

    public static void Install(Action forgetNotices)
    {
        ArgumentNullException.ThrowIfNull(forgetNotices);
        if (handles.Count > 0) return;

        handles.Add(DevActions.Register("Runtime", "Show welcome dialog",
            () => Find.WindowStack.Add(new Welcome(AICoreMod.Settings!, AICoreMod.Runtime!, AICoreMod.ChatGptAccount!)),
            enabled: () => AICoreMod.Settings is not null && AICoreMod.Runtime is not null && AICoreMod.ChatGptAccount is not null));
        handles.Add(DevActions.Register("Runtime", "Open RWAI folder", () => OpenFolder(AICoreMod.Layout!.Root), enabled: () => AICoreMod.Layout is not null));
        handles.Add(DevActions.Register("Runtime", "Forget accepted notices", forgetNotices));

        handles.Add(DevActions.Register("Perception", "Consolidate selected pawn now",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one colonist first");
                if (!(AICoreMod.Consolidator?.Consolidate(pawn) ?? false)) throw new InvalidOperationException("no game, ledger session or online server");
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Consolidator is { } consolidator
                ? $"{pawn.LabelShort}: {consolidator.Waiting(pawn)} events waiting" : "select a pawn", StatusInterval),
            () => SelectedPawn() is not null));
        handles.Add(DevActions.Register("Perception", "Reconsolidate selected pawn from the beginning",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one colonist first");
                var windows = AICoreMod.Consolidator?.Reconsolidate(pawn) ?? throw new InvalidOperationException("no game, ledger session or online server, or a rebuild of this pawn is running");
                DevLog.Actions.Info($"{pawn.LabelShort}: reconsolidating from the beginning in {windows} windows");
            },
            () => SelectedPawn() is { } pawn && AICoreMod.Consolidator?.Rebuilding(pawn) is { } progress
                ? $"{pawn.LabelShort}: {progress.Windows} windows, {progress.Done} done" : "",
            () => SelectedPawn() is { } pawn && AICoreMod.Consolidator?.Rebuilding(pawn) is null));
        handles.Add(DevActions.Register("Perception", "Cancel selected pawn's reconsolidation",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one colonist first");
                if (!(AICoreMod.Consolidator?.CancelReconsolidation(pawn) ?? false)) throw new InvalidOperationException("no reconsolidation of this pawn is running");
            },
            enabled: () => SelectedPawn() is { } pawn && AICoreMod.Consolidator?.Rebuilding(pawn) is not null));
        handles.Add(DevActions.Register("Perception", "Dump selected pawn's events",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var session = AICoreMod.Ledger?.Session ?? throw new InvalidOperationException("no ledger session");
                var events = session.EventsForPawn(pawn.thingIDNumber, 0, int.MaxValue);
                var text = new StringBuilder();
                _ = text.Append(pawn.LabelShort).Append(" (").Append(pawn.thingIDNumber).Append("): ").Append(events.Count).Append(" events\n\n");
                foreach (var e in events)
                    _ = text.Append(e.Seq).Append('\t').Append(e.Tick).Append('\t').Append(e.Kind).Append('\t').Append(e.Severity).Append('\t').Append(e.PayloadJson).Append('\n');
                WriteLog($"events-{pawn.thingIDNumber}", text.ToString());
            },
            enabled: () => SelectedPawn() is not null && AICoreMod.Ledger?.Session is not null));

        handles.Add(DevActions.Register("Profiles", "Reflect selected pawn",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var views = PawnReflection.Views(pawn) ?? throw new InvalidOperationException("the pawn could not be reflected now");
                var measure = views.Measure;
                var text = new StringBuilder();
                _ = text.Append(pawn.LabelShort).Append(" (").Append(pawn.thingIDNumber).Append(")\n")
                    .Append("raw ").Append(measure.Raw).Append(", clean ").Append(measure.Clean).Append(", digest ").Append(measure.Digest).Append(", draft ").Append(measure.Draft).Append(" characters\n\n")
                    .Append("==== draft\n").Append(views.DraftText).Append("\n\n==== digest\n").Append(views.DigestText)
                    .Append("\n\n==== clean\n").Append(views.CleanText).Append("\n\n==== raw\n").Append(views.RawText).Append('\n');
                WriteLog($"profile-{pawn.thingIDNumber}", text.ToString());
            },
            DevActions.Throttled(() => AICoreMod.Profiles is { } profiles ? $"backlog {profiles.Backlog.Count} waiting, {profiles.Backlog.InFlightCount} in flight" : "", StatusInterval),
            () => SelectedPawn() is not null && PawnReflection.CanReflect));
        handles.Add(DevActions.Register("Profiles", "Offer selected pawn to the backlog",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var profiles = AICoreMod.Profiles ?? throw new InvalidOperationException("no profile service");
                if (!ProfileService.Eligible(pawn)) throw new InvalidOperationException($"{pawn.LabelShort} is not a humanlike flesh pawn");
                profiles.Offer(pawn, ProfileTrigger.Seen);
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Profiles is { } profiles
                ? profiles.Backlog.IsPending(pawn.thingIDNumber) ? "pending" : profiles.Backlog.IsKnown(pawn.thingIDNumber) ? "profiled" : "not profiled" : "select a pawn", StatusInterval),
            () => SelectedPawn() is not null && AICoreMod.Profiles is not null));

        handles.Add(DevActions.Register("Ledger", "Checkpoint now",
            () =>
            {
                var session = AICoreMod.Ledger?.Session ?? throw new InvalidOperationException("no ledger session");
                if (!session.CheckpointAsync().Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("the writer did not checkpoint within 5 s");
            },
            enabled: () => AICoreMod.Ledger?.Session is not null));
        handles.Add(DevActions.Register("Ledger", "Show stats",
            () =>
            {
                var session = AICoreMod.Ledger?.Session ?? throw new InvalidOperationException("no ledger session");
                var counts = session.Query.CountByKind();
                DevLog.Ledger.Info($"{session.File.Path}: {session.Query.CountVisibleEvents()} visible events, chain {session.Chain.Json}");
                foreach (var (kind, count) in counts.OrderByDescending(p => p.Value)) DevLog.Ledger.Info($"  {kind}: {count}");
                DevLog.Ledger.Info($"  state keys: art {session.CountStateKeys("art")}, memory {session.CountStateKeys("memory")}, profile {session.CountStateKeys(ProfileRow.Kind)}");
            },
            enabled: () => AICoreMod.Ledger?.Session is not null));

        handles.Add(DevActions.Register("Feed", "Write a test record at every level", () =>
        {
            DevLog.Actions.Trace($"trace test record");
            DevLog.Actions.Debug($"debug test record");
            DevLog.Actions.Info($"info test record", new TraceField("test", "field"));
            DevLog.Actions.Warning($"warning test record");
            DevLog.Actions.Error($"error test record");
        }));
        handles.Add(DevActions.Register("Feed", "Fail a test span", () => throw new InvalidOperationException("the test span failed as asked")));
    }

    private static Pawn? SelectedPawn() => Current.ProgramState == ProgramState.Playing ? Find.Selector?.SingleSelectedThing as Pawn : null;

    // Writes a text file into RWAI/logs/ and opens the folder.
    private static void WriteLog(string name, string text)
    {
        var directory = Path.Combine(AICoreMod.Layout?.Root ?? Path.GetTempPath(), DevLogBundle.Folder);
        _ = Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{name}-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.txt");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        DevLog.Actions.Info($"wrote {path} ({text.Length} characters)");
        OpenFolder(directory);
    }

    private static void OpenFolder(string directory) => Application.OpenURL(new Uri(directory).AbsoluteUri);
}
