using System.Globalization;
using AICore.Diagnostics;
using AICore.Ledger;
using AICore.Profiles;
using RimBridgeServer.Sdk;
using RimWorld;
using Verse;

namespace AICore.Bridge;

// The rwai/* tools. Reads of the ring, the job monitor and the ledger run on the calling thread (they are
// thread-safe); anything that touches game state hops to the game thread through the bridge's dispatcher. The class is
// not static: the bridge skips abstract types, and a static class is abstract and sealed in metadata.
public sealed class RwaiBridgeTools
{
    private const string NoGame = "no game is loaded";
    private const string NoSession = "no ledger session is open (load a game first)";

    [Tool("rwai/get_runtime_status",
        Description = "RWAILib's runtime: the supervisor state and status text, the provider and tier, versions, the server connection, the hosted account, the job counts and the feed ring.",
        ResultDescription = "The runtime report with account, jobs and feed summaries.",
        Tags = ["rwai"])]
    public static object GetRuntimeStatus()
    {
        var report = BuildReport();
        var board = AICoreMod.Client.Monitor.Board;
        var ring = DevLog.Enable();
        return Reply.Ok([
            .. report.ToPayload(),
            new KeyValuePair<string, object?>("pid", Environment.ProcessId),
            new KeyValuePair<string, object?>("jobs", new { queued = board.Queued.Count, inFlight = board.InFlight.Count, maxConcurrent = AICoreMod.Client.MaxConcurrentJobs, finished = board.History.Count }),
            new KeyValuePair<string, object?>("feed", new { head = ring.Head, capacity = ring.Capacity, dropped = ring.Dropped, tick = DevLog.Tick }),
            new KeyValuePair<string, object?>("ledger", AICoreMod.Ledger?.Session is { } session
                ? new { path = session.File.Path, timeline = session.TimelineId, chain = session.Chain.Json, writerFaulted = session.WriterFaulted }
                : null),
        ]);
    }

    [Tool("rwai/runtime",
        Description = "Drive the runtime: start, stop (pause on a hosted provider), restart, update, change_tier (mini, small, medium, large, custom) or change_provider (local, chatgpt, claude_cli, custom; the server picks the model for each task).",
        ResultDescription = "The runtime report after the command.",
        Tags = ["rwai"])]
    public static async Task<object> Runtime(
        IRimBridgeContext ctx,
        [ToolParameter(Description = "start | stop | restart | update | change_tier | change_provider", Required = true)] string action,
        [ToolParameter(Description = "The tier for change_tier")] string? tier = null,
        [ToolParameter(Description = "The provider for change_provider, by enum or wire name")] string? provider = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (AICoreMod.Settings is not { } settings || AICoreMod.Runtime is not { } runtime || AICoreMod.Layout is not { } layout)
            return Reply.Error("the runtime is not built yet");
        var commands = new RuntimeCommands(settings, runtime, layout);
        var error = await OnGameThread(ctx, () =>
        {
            switch (action.Trim().ToUpperInvariant())
            {
                case "START":
                    commands.Run(RuntimeAction.Start);
                    return null;
                case "STOP":
                case "PAUSE":
                    commands.Run(RuntimeAction.Stop);
                    return null;
                case "RESTART":
                    commands.Run(RuntimeAction.Restart);
                    return null;
                case "UPDATE":
                    commands.Run(RuntimeAction.Update);
                    return null;
                case "CHANGE_TIER":
                    if (!Enum.TryParse<ModelSize>(tier ?? "", ignoreCase: true, out var size)) return $"unknown tier '{tier}'";
                    commands.ChangeTier(size);
                    return null;
                case "CHANGE_PROVIDER":
                    if (ParseProvider(provider) is not { } chosen) return $"unknown provider '{provider}'";
                    commands.ChangeProvider(chosen);
                    return null;
                default:
                    return $"unknown action '{action}'";
            }
        }).ConfigureAwait(false);
        return error is null ? Reply.Ok([.. BuildReport().ToPayload()]) : Reply.Error(error);
    }

    [Tool("rwai/list_events",
        Description = "Ledger events visible to the current game: a pawn's events since a tick, or one kind, or the most recent. Paged under a character budget.",
        ResultDescription = "events (seq, tick, kind, severity, pawns with roles, payload JSON) and page.",
        Tags = ["rwai"])]
    public static object ListEvents(
        [ToolParameter(Description = "A pawn id number; 0 for any pawn")] int pawn = 0,
        [ToolParameter(Description = "An EventKind name (Letter, Message, Death, Downed, MentalState, Incident, Tale, Interaction, Thought, Conversation, Note, ArtDescribed)")] string? kind = null,
        [ToolParameter(Description = "Only events at or after this game tick, for a pawn")] long sinceTick = 0,
        [ToolParameter(Description = "At most this many events from the query")] int limit = 100,
        [ToolParameter(Description = "Page offset")] int offset = 0)
    {
        if (AICoreMod.Ledger?.Session is not { } session) return Reply.Error(NoSession);
        var most = limit <= 0 ? 100 : limit;
        IReadOnlyList<StoredEvent> events;
        if (pawn != 0) events = session.Query.EventsForPawn(pawn, sinceTick, most);
        else if (!string.IsNullOrWhiteSpace(kind))
        {
            if (!Enum.TryParse<EventKind>(kind.Trim(), ignoreCase: true, out var parsed)) return Reply.Error($"unknown event kind '{kind}'");
            events = session.Query.EventsByKind(parsed, most);
        }
        else events = session.Query.RecentEvents(most);
        var (items, page) = BridgePaging.Take(events, offset, most, ShapeEvent);
        return Reply.Page("events", items, page);
    }

    [Tool("rwai/list_conversations",
        Description = "Conversations the ledger holds for the current game, newest first: who spoke, the trigger, the lines with the current names, the sides' thoughts, the escalation, the ending the game decided, the gist and the topics the lines touched. A pawn id limits them to its own.",
        ResultDescription = "conversations (seq, tick, triggerTick, trigger, def, logId, place, speakers, lines, sides, escalation, pawns with roles) and page.",
        Tags = ["rwai"])]
    public static object ListConversations(
        [ToolParameter(Description = "A pawn id number; 0 for any pawn")] int pawn = 0,
        [ToolParameter(Description = "At most this many conversations from the query")] int limit = 50,
        [ToolParameter(Description = "Page offset")] int offset = 0)
    {
        if (AICoreMod.Ledger?.Session is not { } session) return Reply.Error(NoSession);
        var most = limit <= 0 ? 50 : limit;
        var events = pawn != 0
            ? [.. session.Query.EventsForPawn(pawn, 0, most * 4).Where(e => e.Kind == EventKind.Conversation).Take(most)]
            : session.Query.EventsByKind(EventKind.Conversation, most);
        var (items, page) = BridgePaging.Take(events, offset, most, ShapeConversation);
        return Reply.Page("conversations", items, page);
    }

    [Tool("rwai/list_salience",
        Description = "The latest visible salience row per event for a pawn after a seq: the model's score, decay class, openness (null: not judged) and reason.",
        ResultDescription = "salience rows and page.",
        Tags = ["rwai"])]
    public static object ListSalience(
        [ToolParameter(Description = "The pawn id number", Required = true)] int pawn,
        [ToolParameter(Description = "Only rows whose event seq is after this")] long sinceSeq = 0,
        [ToolParameter(Description = "Page offset")] int offset = 0)
    {
        if (AICoreMod.Ledger?.Session is not { } session) return Reply.Error(NoSession);
        var rows = session.Query.SalienceForPawn(pawn, sinceSeq);
        var (items, page) = BridgePaging.Take(rows, offset, BridgePaging.DefaultLimit, ShapeSalience);
        return Reply.Page("salience", items, page, ("pawn", pawn));
    }

    [Tool("rwai/get_memory",
        Description = "A pawn's consolidated memory row and its top memories (scored events ranked by decayed weight).",
        ResultDescription = "memory (text, consolidatedThroughSeq, consolidatedTick, scored), waiting event count and topMemories.",
        Tags = ["rwai"])]
    public static object GetMemory(
        [ToolParameter(Description = "The pawn id number", Required = true)] int pawn,
        [ToolParameter(Description = "How many top memories")] int limit = 20)
    {
        if (AICoreMod.Ledger?.Session is not { } session) return Reply.Error(NoSession);
        var row = session.LatestState(PawnMemoryState.Kind, PawnMemoryState.Key(pawn));
        var state = row is null ? null : PawnMemoryState.FromJson(row.PayloadJson);
        var window = session.Query.PawnWindow(pawn, state?.ConsolidatedThroughSeq ?? 0);
        var top = session.Query.TopMemories(pawn, limit <= 0 ? 20 : limit, Math.Max(0, DevLog.Tick));
        return Reply.Ok(
            ("pawn", pawn),
            ("memory", state is null ? null : new { text = GameNames.Render(state.Text), consolidatedThroughSeq = state.ConsolidatedThroughSeq, consolidatedTick = state.ConsolidatedTick, scored = state.Scored }),
            ("waiting", window.Count),
            ("topMemories", top.Select(m => new
            {
                seq = m.Event.Seq,
                tick = m.Event.Tick,
                kind = m.Event.Kind.ToString(),
                score = m.Salience.Score,
                decay = m.Salience.Decay.ToString(),
                openness = m.Salience.Openness?.ToString(),
                weight = Math.Round(m.Weight, 3),
                reason = m.Salience.Reason is null ? null : GameNames.Render(m.Salience.Reason),
                payload = m.Event.PayloadJson,
            }).ToList()));
    }

    [Tool("rwai/list_trace",
        Description = "The diagnostics feed with the window's filters: records after a seq (incremental reads), a minimum level, one category, a search (words over message, category and fields; key:value; span:<id>). Paged under a character budget.",
        ResultDescription = "records (seq, utc, tick, thread, category, level, kind, message, span ids, duration, fields), head (the ring's newest seq) and page.",
        Tags = ["rwai"])]
    public static object ListTrace(
        [ToolParameter(Description = "Only records with a seq after this")] long sinceSeq = 0,
        [ToolParameter(Description = "Trace, Debug, Info, Warning or Error; the lowest level shown")] string? level = null,
        [ToolParameter(Description = "One category name, such as Rpc or RWAI Core")] string? category = null,
        [ToolParameter(Description = "The feed window's search syntax")] string? search = null,
        [ToolParameter(Description = "At most this many records")] int limit = BridgePaging.DefaultLimit,
        [ToolParameter(Description = "Page offset")] int offset = 0)
    {
        if (level is not null && TraceQuery.ParseLevel(level) is null) return Reply.Error($"unknown level '{level}'");
        var ring = DevLog.Enable();
        var view = TraceQuery.Configure(ring, level, category, search, DevLog.Categories.Select(c => c.Name));
        var records = TraceQuery.After(view, sinceSeq);
        var (items, page) = BridgePaging.Take(records, offset, limit, TraceQuery.Shape);
        return Reply.Page("records", items, page, ("head", ring.Head), ("dropped", ring.Dropped),
            ("categories", DevLog.Categories.Select(c => new { name = c.Name, captures = c.MinLevel.ToString() }).ToList()));
    }

    [Tool("rwai/list_jobs",
        Description = "What the job client holds: the queue in order, every job in flight in the order sent (kind, subject, sent time, elapsed), up to the server's maxConcurrent at once, and the newest finished jobs (duration, outcome, result summary).",
        ResultDescription = "queued, inFlight (a list), history, maxConcurrent and connected.",
        Tags = ["rwai"])]
    public static object ListJobs()
    {
        var board = AICoreMod.Client.Monitor.Board;
        var now = DateTime.UtcNow;
        return Reply.Ok(
            ("connected", AICoreMod.Client.IsConnected),
            ("maxConcurrent", AICoreMod.Client.MaxConcurrentJobs),
            ("queued", board.Queued.Select(e => ShapeJob(e, now)).ToList()),
            ("inFlight", board.InFlight.Select(e => ShapeJob(e, now)).ToList()),
            ("history", board.History.Select(e => ShapeJob(e, now)).ToList()));
    }

    [Tool("rwai/cancel_job",
        Description = "Cancels a job by id: a queued job is dropped, a job in flight is cancelled on the server through $/cancelRequest.",
        Tags = ["rwai"])]
    public static object CancelJob([ToolParameter(Description = "The job id from rwai/list_jobs", Required = true)] uint jobId)
    {
        AICoreMod.Client.Cancel(jobId);
        return Reply.Ok(("jobId", jobId));
    }

    [Tool("rwai/restart_game",
        Description = "Restarts RimWorld the way its mod list does after a change (GenCommandLine.Restart): the game quits, stopping the AI server on the way, and relaunches with the same command line, which loads changed mod assemblies. Unsaved progress is lost, so save first when it matters. The endpoint goes away and comes back with the new process; poll rwai/get_runtime_status until it answers with a different pid.",
        ResultDescription = "pid, the process that is about to exit.",
        Tags = ["rwai"])]
    public static object RestartGame()
    {
        // a second from now, so this reply leaves before the quit tears the endpoint down
        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => GameThread.Perform(GenCommandLine.Restart), TaskScheduler.Default);
        return Reply.Ok(("pid", Environment.ProcessId));
    }

    [Tool("rwai/list_actions",
        Description = "The dev actions registered on the diagnostics window's Actions tab, by category, with each one's status text and whether it is enabled now.",
        Tags = ["rwai"])]
    public static async Task<object> ListActions(IRimBridgeContext ctx)
    {
        var groups = await OnGameThread(ctx, () => DevActions.Groups.Select(g => new
        {
            category = g.Category,
            actions = g.Actions.Select(a => new { label = a.Label, status = a.StatusText(), enabled = a.IsEnabled() }).ToList(),
        }).ToList()).ConfigureAwait(false);
        return Reply.Ok(("groups", groups));
    }

    [Tool("rwai/run_action",
        Description = "Runs a dev action by category and label on the game thread (see rwai/list_actions); a selection-based action needs rwai/select_pawn first.",
        ResultDescription = "The action's outcome: failed flag and message.",
        Tags = ["rwai"])]
    public static async Task<object> RunAction(
        IRimBridgeContext ctx,
        [ToolParameter(Description = "The category, such as Perception", Required = true)] string category,
        [ToolParameter(Description = "The label, such as Consolidate selected pawn now", Required = true)] string label)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(label);
        var action = DevActions.Groups.FirstOrDefault(g => string.Equals(g.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
            ?.Actions.FirstOrDefault(a => string.Equals(a.Label, label.Trim(), StringComparison.OrdinalIgnoreCase));
        if (action is null) return Reply.Error($"no action '{label}' under '{category}'");
        var outcome = await OnGameThread(ctx, () => action.IsEnabled() ? DevActions.Run(action) : null).ConfigureAwait(false);
        return outcome is null
            ? Reply.Error($"'{label}' is disabled now: {action.StatusText()}")
            : Reply.Ok(("category", action.Category), ("label", action.Label), ("failed", outcome.Failed), ("message", outcome.Message), ("status", action.StatusText()));
    }

    [Tool("rwai/select_pawn",
        Description = "Selects one pawn (by id number, ThingID, short name or full name) so the selection-based actions and tools work without a mouse.",
        ResultDescription = "The selected pawn, or the candidates when the name is ambiguous.",
        Tags = ["rwai"])]
    public static async Task<object> SelectPawn(IRimBridgeContext ctx, [ToolParameter(Description = "Id number, ThingID or name", Required = true)] string pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return await OnGameThread(ctx, () =>
        {
            if (Current.ProgramState != ProgramState.Playing) return Reply.Error(NoGame);
            var found = PawnLookup.Find(pawn);
            if (found.Count != 1) return found.Count == 0 ? Reply.Error($"no pawn matches '{pawn}'") : Reply.Ok(("ambiguous", true), ("candidates", found.Select(PawnLookup.Describe).ToList()));
            Find.Selector.ClearSelection();
            Find.Selector.Select(found[0], playSound: false);
            return Reply.Ok(("pawn", PawnLookup.Describe(found[0])));
        }).ConfigureAwait(false);
    }

    [Tool("rwai/select_thing",
        Description = "Selects one spawned thing on any map by its ThingID (with or without the Thing_ prefix the bridge's own tools print), so its inspect tabs, an artwork's Art tab among them, open through rimworld/open_inspect_tab.",
        ResultDescription = "The selected thing: ThingID, def, label, map and position.",
        Tags = ["rwai"])]
    public static async Task<object> SelectThing(IRimBridgeContext ctx, [ToolParameter(Description = "ThingID, such as SculptureSmall73804", Required = true)] string thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        var id = thing.Trim();
        if (id.StartsWith("Thing_", StringComparison.Ordinal)) id = id["Thing_".Length..];
        return await OnGameThread(ctx, () =>
        {
            if (Current.ProgramState != ProgramState.Playing) return Reply.Error(NoGame);
            var found = Find.Maps.SelectMany(map => map.listerThings.AllThings).FirstOrDefault(t => string.Equals(t.ThingID, id, StringComparison.Ordinal));
            if (found is null) return Reply.Error($"no spawned thing has the id '{id}'");
            if (found.Map != Find.CurrentMap) Current.Game.CurrentMap = found.Map;
            Find.Selector.ClearSelection();
            Find.Selector.Select(found, playSound: false);
            return Reply.Ok(("thing", found.ThingID), ("def", found.def.defName), ("label", found.LabelCap.ToString()), ("map", found.Map.Index), ("x", found.Position.x), ("z", found.Position.z));
        }).ConfigureAwait(false);
    }

    [Tool("rwai/list_pawns",
        Description = "The pawns alive on the maps, in caravans and in transit, with ids; colonists only by default.",
        Tags = ["rwai"])]
    public static async Task<object> ListPawns(IRimBridgeContext ctx, [ToolParameter(Description = "Include every faction's pawns")] bool all = false)
    {
        return await OnGameThread(ctx, () =>
        {
            if (Current.ProgramState != ProgramState.Playing) return Reply.Error(NoGame);
            var pawns = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive.Where(p => all || p.IsColonist).Select(PawnLookup.Describe).ToList();
            return Reply.Ok(("pawns", pawns));
        }).ConfigureAwait(false);
    }

    [Tool("rwai/consolidate_now",
        Description = "Starts a consolidation for a pawn now, whatever the lull rules say; the result lands in the ledger when the server answers (watch rwai/list_jobs and rwai/get_memory). With fromStart, re-sorts the pawn's whole history instead: windows of up to 40 events oldest first, each anchored only on what the run has written, one after another.",
        ResultDescription = "pawn and waiting (events since the last consolidation), or with fromStart the window count.",
        Tags = ["rwai"])]
    public static async Task<object> ConsolidateNow(
        IRimBridgeContext ctx,
        [ToolParameter(Description = "Id number, ThingID or name", Required = true)] string pawn,
        [ToolParameter(Description = "Re-sort the pawn's whole history from the first event; the new scores and memory are new rows that supersede the earlier ones")] bool fromStart = false)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return await OnGameThread(ctx, () =>
        {
            var (found, error) = Resolve(pawn);
            if (found is null) return error!;
            var consolidator = AICoreMod.Consolidator;
            if (consolidator is null) return Reply.Error("the consolidator is not built yet");
            if (fromStart)
            {
                return consolidator.Reconsolidate(found) is { } windows
                    ? Reply.Ok(("pawn", PawnLookup.Describe(found)), ("fromStart", true), ("windows", windows))
                    : Reply.Error("no game, ledger session or online server, or a rebuild or consolidation of this pawn is in flight");
            }
            var waiting = consolidator.Waiting(found);
            return consolidator.Consolidate(found)
                ? Reply.Ok(("pawn", PawnLookup.Describe(found)), ("waiting", waiting))
                : Reply.Error("no game, ledger session or online server for a consolidation, or one of this pawn is in flight");
        }).ConfigureAwait(false);
    }

    [Tool("rwai/reflect_pawn",
        Description = "Runs the profile pipeline on a pawn (raw, clean, digest, draft) and returns the sizes with the digest and draft texts, and the pawn's encounter (where and how the player first met it) as the origin job receives it, with the stored row.",
        Tags = ["rwai"])]
    public static async Task<object> ReflectPawn(
        IRimBridgeContext ctx,
        [ToolParameter(Description = "Id number, ThingID or name", Required = true)] string pawn,
        [ToolParameter(Description = "Also return the clean text")] bool includeClean = false)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return await OnGameThread(ctx, () =>
        {
            var (found, error) = Resolve(pawn);
            if (found is null) return error!;
            var views = PawnReflection.Views(found);
            if (views is null) return Reply.Error("the pawn cannot be reflected now (not playing, or a save is in progress)");
            var measure = views.Measure;
            var encounter = AICoreMod.Profiles?.Encounters.Read(found.thingIDNumber);
            return Reply.Ok(
                ("pawn", PawnLookup.Describe(found)),
                ("measure", new { raw = measure.Raw, clean = measure.Clean, digest = measure.Digest, draft = measure.Draft }),
                ("draft", views.DraftText),
                ("digest", views.DigestText),
                ("clean", includeClean ? views.CleanText : null),
                ("encounter", encounter is null ? null : EncounterRecorder.Render(encounter)),
                ("encounterRow", encounter?.ToJson()),
                ("backlog", AICoreMod.Profiles is { } profiles ? new { waiting = profiles.Backlog.Count, inFlight = profiles.Backlog.InFlightCount } : null));
        }).ConfigureAwait(false);
    }

    private static (Pawn? Pawn, IReadOnlyDictionary<string, object?>? Error) Resolve(string query)
    {
        if (Current.ProgramState != ProgramState.Playing) return (null, Reply.Error(NoGame));
        var found = PawnLookup.Find(query);
        return found.Count switch
        {
            0 => (null, Reply.Error($"no pawn matches '{query}'")),
            1 => (found[0], null),
            _ => (null, Reply.Error($"'{query}' is ambiguous: " + string.Join(", ", found.Select(p => $"{p.LabelShort} ({p.thingIDNumber})")))),
        };
    }

    private static Task<T> OnGameThread<T>(IRimBridgeContext? ctx, Func<T> func) =>
        ctx is null || ctx.MainThread.IsMainThread ? Task.FromResult(func()) : ctx.MainThread.InvokeAsync(func);

    private static ModelProvider? ParseProvider(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        if (Enum.TryParse<ModelProvider>(trimmed, ignoreCase: true, out var provider)) return provider;
        foreach (var candidate in Enum.GetValues<ModelProvider>())
        {
            if (string.Equals(ModelProviders.WireName(candidate), trimmed, StringComparison.OrdinalIgnoreCase)) return candidate;
        }
        return null;
    }

    private static RuntimeReport BuildReport()
    {
        var settings = AICoreMod.Settings;
        var runtime = AICoreMod.Runtime;
        var snapshot = runtime?.Snapshot;
        var layout = AICoreMod.Layout;
        var serverVersion = "";
        try
        {
            if (layout is not null && File.Exists(layout.Version)) serverVersion = File.ReadAllText(layout.Version).Trim();
        }
        catch (IOException)
        {
            serverVersion = "";
        }
        var account = AICoreMod.ChatGptAccount;
        var live = account?.Live;
        return new RuntimeReport(
            snapshot?.State.ToString() ?? "unbuilt",
            snapshot?.Status.ToString() ?? "",
            snapshot?.Text ?? "",
            runtime is not null && settings is not null && runtime.IsInstalled(settings.ActiveModelSize),
            settings?.Provider.ToString() ?? "",
            settings is null ? "" : ModelProviders.WireName(settings.Provider),
            AICoreMod.Server?.Transport?.Provider?.TierModels?.ToDictionary(entry => entry.Tier, entry => entry.Model, StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal),
            settings?.ActiveModelSize.ToString() ?? "",
            serverVersion,
            AICoreMod.Instance?.Content.ModMetaData.ModVersion ?? "",
            VersionControl.CurrentVersionStringWithRev,
            AICoreMod.Client.IsConnected,
            account is null ? null : new AccountReport(account.SignedIn, account.AccountName, live?.NeedsLogin ?? !account.SignedIn, account.Limit, live?.LimitDetail ?? "", live?.LastError ?? "", live?.Model ?? ""));
    }

    internal static object ShapeSalience(SalienceRow r) => new { seq = r.Seq, eventSeq = r.EventSeq, score = r.Score, decay = r.Decay.ToString(), openness = r.Openness?.ToString(), reason = r.Reason is null ? null : GameNames.Render(r.Reason) };

    internal static object ShapeEvent(StoredEvent e) => new
    {
        seq = e.Seq,
        tick = e.Tick,
        kind = e.Kind.ToString(),
        severity = e.Severity,
        pawns = e.Pawns.Select(p => new { id = p.Pawn, role = p.Role.ToString() }).ToList(),
        payload = e.PayloadJson,
    };

    internal static object ShapeConversation(StoredEvent e)
    {
        if (e.DecodePayload() is not EventPayload.Conversation c) return ShapeEvent(e);
        string Speaker(int index) => index >= 0 && index < c.Speakers.Count ? GameNames.Render(NameTokens.Token(NameKeys.Pawn(c.Speakers[index].Id), c.Speakers[index].Name)) : "?";
        return new
        {
            seq = e.Seq,
            tick = e.Tick,
            triggerTick = c.TriggerTick,
            trigger = c.Trigger,
            def = c.Def,
            logId = c.LogId,
            place = c.Place,
            severity = e.Severity,
            speakers = c.Speakers.Select(p => new { id = p.Id, name = p.Name }).ToList(),
            lines = c.Lines.Select(l => $"{Speaker(l.Speaker)}{(l.Thought == true ? " (thought)" : "")}: {GameNames.Render(l.Text)}").ToList(),
            sides = c.Sides?.Select(s => new { from = Speaker(s.From), to = Speaker(s.To), thought = s.Thought, opinion = s.Opinion }).ToList(),
            escalation = c.Escalation,
            ending = c.Ending,
            gist = c.Gist is null ? null : GameNames.Render(c.Gist),
            topics = c.Topics?.Select(t => new { speaker = Speaker(t.Speaker), kind = t.Kind, key = t.Key, told = t.Told }).ToList(),
            pawns = e.Pawns.Select(p => new { id = p.Pawn, role = p.Role.ToString() }).ToList(),
        };
    }

    private static object ShapeJob(JobEntry e, DateTime now) => new
    {
        jobId = e.JobId,
        kind = e.Kind,
        subject = e.Subject,
        queued = e.Queued.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        sent = e.Sent?.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        elapsedMs = e.Finished is null ? (double?)Math.Round(e.Elapsed(now).TotalMilliseconds) : null,
        durationMs = e.Duration is { } d ? Math.Round(d.TotalMilliseconds) : (double?)null,
        outcome = e.Outcome?.ToString(),
        summary = e.Summary,
    };
}
