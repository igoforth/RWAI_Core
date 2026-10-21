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
                if (!(AICoreMod.Consolidator?.Consolidate(pawn) ?? false)) throw new InvalidOperationException("no game, ledger session or online server, or the pawn already has a consolidation in flight");
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Consolidator is { } consolidator
                ? $"{pawn.LabelShort}: {consolidator.Waiting(pawn)} events waiting" : "select a pawn", StatusInterval),
            () => SelectedPawn() is not null));
        handles.Add(DevActions.Register("Perception", "Reconsolidate selected pawn from the beginning",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one colonist first");
                var windows = AICoreMod.Consolidator?.Reconsolidate(pawn) ?? throw new InvalidOperationException("no game, ledger session or online server, or a rebuild or consolidation of this pawn is in flight");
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

        InstallProfiles();
        InstallStartingStories();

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
                DevLog.Ledger.Info($"  state keys: art {session.CountStateKeys("art")}, memory {session.CountStateKeys("memory")}, origin {session.CountStateKeys(PawnOrigin.Kind)}, persona {session.CountStateKeys(Persona.Kind)}, saga {session.CountStateKeys(PawnSaga.Kind)}");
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

    // The new-game screen's stories (StartingStories), for its character page.
    private static void InstallStartingStories()
    {
        handles.Add(DevActions.Register("Profiles", "New-game screen: write selected pawn's story again",
            () =>
            {
                var pawn = StartingStories.Selected() ?? throw new InvalidOperationException("open the new-game screen's character page first");
                var starting = AICoreMod.Starting ?? throw new InvalidOperationException("no starting stories");
                if (starting.StoryOf(pawn) is null) throw new InvalidOperationException("the pawn has no story on this screen (not a person, or the page has not drawn yet)");
                starting.Retry(pawn);
            },
            DevActions.Throttled(() => StartingStories.Selected() is { } pawn && AICoreMod.Starting is { } starting
                ? $"{pawn.LabelShort}: {starting.StoryOf(pawn)?.Phase.ToString() ?? "no story"}; {starting.Board.ReadyCount} ready, {starting.Board.WritingCount} writing of {starting.Board.Count}" : "", StatusInterval),
            () => StartingStories.Selected() is not null && AICoreMod.Starting is not null));
        handles.Add(DevActions.Register("Profiles", "New-game screen: dump the stories",
            () =>
            {
                var starting = AICoreMod.Starting ?? throw new InvalidOperationException("no starting stories");
                var text = new StringBuilder();
                foreach (var pawn in Find.GameInitData?.startingAndOptionalPawns ?? [])
                {
                    if (pawn is null) continue;
                    var story = starting.Board.Of(pawn.thingIDNumber);
                    _ = text.Append(pawn.LabelShort).Append(" (").Append(pawn.thingIDNumber).Append("): ")
                        .Append(story is null ? "no story" : $"{story.Phase} since {story.Since:HH:mm:ss}, job {story.JobId?.ToString(CultureInfo.InvariantCulture) ?? "none"}{(story.Error is { } error ? ", " + error : "")}")
                        .Append("\nfingerprint now: ").Append(StartingStories.Fingerprint(pawn)).Append("\nwritten for:     ").Append(story?.Fingerprint ?? "-").Append('\n');
                    if (story?.Origin is { } origin)
                    {
                        _ = text.Append("origin (stored): ").Append(origin.Text).Append("\nchildhood: ").Append(origin.Childhood ?? "-")
                            .Append("\nadulthood: ").Append(origin.Adulthood ?? "-").Append("\nlanguage: ").Append(origin.Language?.ToString() ?? "-").Append('\n');
                    }
                    _ = text.Append('\n');
                }
                WriteLog("starting-stories", text.ToString());
            },
            enabled: () => StartingStories.Configuring && AICoreMod.Starting is not null));
    }

    private static void InstallProfiles()
    {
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
                if (!ProfileService.Eligible(pawn)) throw new InvalidOperationException($"{pawn.LabelShort} gets no profile (not humanlike, or its race opts out)");
                profiles.Offer(pawn, ProfileTrigger.Seen);
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Profiles is { } profiles
                ? profiles.Backlog.IsPending(pawn.thingIDNumber) ? "pending" : profiles.Backlog.IsKnown(pawn.thingIDNumber) ? "profiled" : "not profiled" : "select a pawn", StatusInterval),
            () => SelectedPawn() is not null && AICoreMod.Profiles is not null));

        handles.Add(DevActions.Register("Profiles", "Write selected pawn's origin and persona now",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var profiles = AICoreMod.Profiles ?? throw new InvalidOperationException("no profile service");
                if (!ProfileService.Eligible(pawn)) throw new InvalidOperationException($"{pawn.LabelShort} gets no profile (not humanlike, or its race opts out)");
                if (!profiles.ProfileNow(pawn)) throw new InvalidOperationException("no game, ledger session or online server, the pawn has a job in flight, or it cannot be reflected now");
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Profiles is { } profiles
                ? profiles.IsWriting(pawn.thingIDNumber) ? "writing" : profiles.GaveUp(pawn.thingIDNumber) ? "given up this session" : profiles.Persona(pawn.thingIDNumber) is null ? "no persona" : "has a persona"
                : "select a pawn", StatusInterval),
            () => SelectedPawn() is { } pawn && AICoreMod.Profiles is { } profiles && !profiles.IsWriting(pawn.thingIDNumber)));
        handles.Add(DevActions.Register("Profiles", "Split selected pawn's origin again",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var profiles = AICoreMod.Profiles ?? throw new InvalidOperationException("no profile service");
                if (!profiles.SplitAgain(pawn.thingIDNumber)) throw new InvalidOperationException($"{pawn.LabelShort} has no origin yet");
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Profiles is { } profiles
                ? profiles.SplitPending(pawn.thingIDNumber) ? "queued" : profiles.Origin(pawn.thingIDNumber) is { } origin ? origin.NeedsSplit ? origin.HasParts ? "stale split" : "not split" : "split" : "no origin"
                : "select a pawn", StatusInterval),
            () => SelectedPawn() is not null && AICoreMod.Profiles?.Session is not null));
        handles.Add(DevActions.Register("Profiles", "Write a saga entry from selected pawn's top event",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var profiles = AICoreMod.Profiles ?? throw new InvalidOperationException("no profile service");
                var session = AICoreMod.Ledger?.Session ?? throw new InvalidOperationException("no ledger session");
                var top = session.Query.SalienceForPawn(pawn.thingIDNumber)
                    .OrderByDescending(s => s.Score).ThenByDescending(s => s.EventSeq).FirstOrDefault()
                    ?? throw new InvalidOperationException($"{pawn.LabelShort} has no scored events; consolidate first");
                if (!profiles.SagaFor(pawn.thingIDNumber, top.EventSeq)) throw new InvalidOperationException($"event {top.EventSeq} is in the saga already, a saga entry is being written, or no game is running");
                DevLog.Actions.Info($"{pawn.LabelShort}: saga entry from event {top.EventSeq} (score {top.Score}, {top.Decay}): {(top.Reason is null ? null : GameNames.Render(top.Reason))}");
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Profiles is { } profiles
                ? $"{profiles.Saga(pawn.thingIDNumber)?.Entries.Count ?? 0} of {SagaLimits.MaxEntries} entries{(profiles.WritingSaga(pawn.thingIDNumber) ? ", writing" : "")}"
                : "select a pawn", StatusInterval),
            () => SelectedPawn() is not null && AICoreMod.Ledger?.Session is not null));
        handles.Add(DevActions.Register("Profiles", "Dump selected pawn's encounter",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var profiles = AICoreMod.Profiles ?? throw new InvalidOperationException("no profile service");
                var id = pawn.thingIDNumber;
                var stored = profiles.Encounters.Read(id) ?? throw new InvalidOperationException(ProfileService.BornInColony(pawn)
                    ? $"{pawn.LabelShort} was born in the colony and has no encounter"
                    : $"{pawn.LabelShort} has no encounter yet; the backlog or the colonist sweep writes the fallback");
                var rendered = EncounterRecorder.Render(stored);
                WriteLog($"encounter-{id}", $"{rendered}\n\n==== stored\n{stored.ToJson()}\n");
                DevLog.Actions.Info($"{pawn.LabelShort}: {rendered}");
            },
            DevActions.Throttled(() => SelectedPawn() is { } pawn && AICoreMod.Profiles is { } profiles
                ? profiles.Encounters.Has(pawn.thingIDNumber) ? "recorded" : "none" : "select a pawn", StatusInterval),
            () => SelectedPawn() is not null && AICoreMod.Profiles?.Session is not null));
        handles.Add(DevActions.Register("Profiles", "Dump selected pawn's card",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var profiles = AICoreMod.Profiles ?? throw new InvalidOperationException("no profile service");
                var id = pawn.thingIDNumber;
                // the card a job reads: only the parts in the current language
                var card = profiles.Card(id, pawn.LabelShort) ?? "(no card: the pawn has no part in the current language yet)";
                WriteLog($"card-{id}", $"{card}\n({card.Length} characters, about {PawnCard.Tokens(card)} tokens)\n");
            },
            enabled: () => SelectedPawn() is not null && AICoreMod.Profiles?.Session is not null));
        handles.Add(DevActions.Register("Profiles", "Translate selected pawn's records now",
            () =>
            {
                var pawn = SelectedPawn() ?? throw new InvalidOperationException("select one pawn first");
                var profiles = AICoreMod.Profiles ?? throw new InvalidOperationException("no profile service");
                if (!profiles.Translations.Now(pawn.thingIDNumber))
                    throw new InvalidOperationException("its records are all in the current language already, a translation of them is running, or no ledger session or online server is there");
                DevLog.Actions.Info($"{pawn.LabelShort}: translating its records into {RecordTranslator.Language}");
            },
            DevActions.Throttled(() =>
            {
                if (AICoreMod.Profiles is not { } profiles) return "";
                var (rows, pawns) = profiles.Translations.Census();
                var selected = SelectedPawn() is { } pawn
                    ? $"; {pawn.LabelShort}: {(profiles.Translations.InFlight(pawn.thingIDNumber) ? "translating" : profiles.StoredRecords(pawn.thingIDNumber).Mismatched(RecordTranslator.Language) is var own and > 0 ? $"{own} rows in another language" : "in the current language")}"
                    : "";
                return $"{rows} rows of {pawns} pawns in another language than {RecordTranslator.Language}, {profiles.Translations.Waiting} waiting, {profiles.Translations.Running} running{selected}";
            }, StatusInterval),
            () => SelectedPawn() is not null && AICoreMod.Profiles?.Session is not null));
    }

    // The selected pawn in a game, or the pawn the new-game screen's character page shows.
    private static Pawn? SelectedPawn() => Current.ProgramState == ProgramState.Playing ? Find.Selector?.SingleSelectedThing as Pawn : StartingStories.Selected();

    // Writes a text file into RWAI/logs/ and opens the folder.
    private static void WriteLog(string name, string text)
    {
        var directory = DevFeedRegistration.LogsDirectory;
        _ = Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{name}-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.txt");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        DevLog.Actions.Info($"wrote {path} ({text.Length} characters)");
        OpenFolder(directory);
    }

    private static void OpenFolder(string directory) => Application.OpenURL(new Uri(directory).AbsoluteUri);
}
