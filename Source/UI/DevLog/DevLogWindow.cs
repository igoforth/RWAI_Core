using System.Globalization;
using AICore.Diagnostics;
using LudeonTK;
using UnityEngine;
using Verse;

namespace AICore;

// The diagnostics feed: a dev-mode window over DevLog's ring with a Feed tab (filter, search, span folding, a
// detail pane, copy and export), one tab per registered board (AICore's Server jobs: queued, in flight and
// finished, with cancel) and the Actions tab. It reads only what the feed holds and mods register. Draggable and resizable like the vanilla log, opened from the RWAI main button, the debug action or
// the Runtime card. The view state is static so the window reopens where it was; the window reads the ring only
// while it is open. Following is implicit: scrolled to the bottom, the listing stays pinned to the newest row;
// scrolled anywhere else, it stays exactly there while the view pauses and counts what arrives, and scrolling
// back to the bottom or "Jump to newest" catches up.
public sealed class DevLogWindow : Window_Dev
{
    private const string Title = "RWAI diagnostics";
    private const float ButtonHeight = 22f;
    private static readonly Color AltRow = new(0.17f, 0.17f, 0.17f, 0.85f);
    private static readonly Color SelectedRow = new(0.25f, 0.25f, 0.17f, 0.85f);
    private static readonly Color DetailBackground = new(0.1f, 0.1f, 0.1f, 0.5f);
    private static readonly Color Border = new(0.3f, 0.3f, 0.3f, 1f);
    private static readonly Color Dim = new(1f, 1f, 1f, 0.45f);
    private static readonly Color OpenSpan = new(1f, 0.75f, 0.3f);
    private static readonly Color Failed = new(1f, 0.4f, 0.4f);
    private static readonly Color Cancelled = new(0.8f, 0.8f, 0.5f);

    private const string FeedTab = "Feed";
    private const string ActionsTab = "Actions";

    private static readonly DevLogView view = new(DevLog.Enable());
    private static string tab = FeedTab;
    private static Vector2 listScroll;
    private static Vector2 detailScroll;
    private static Vector2 boardScroll;
    private static Vector2 actionsScroll;
    private static string actionSearch = "";
    private static float detailHeight = DevLogLayout.DefaultDetailHeight;
    private static TraceRecord? selected;
    private static string? lastExport;
    private static Task<string>? export;
    private static readonly Dictionary<string, string> truncated = new(StringComparer.Ordinal);
    private static long foldRequest;
    private bool borderDragging;

    public DevLogWindow()
    {
        optionalTitle = Title;
        resizeable = true;
        draggable = true;
        doCloseX = true;
        closeOnAccept = false;
        closeOnCancel = false;
        preventCameraMotion = false;
        drawInScreenshotMode = true;
        windowRect.x = 20f;
        windowRect.y = 20f;
    }

    public override Vector2 InitialSize => new(Mathf.Min(UI.screenWidth - 40f, 1100f), Mathf.Min(UI.screenHeight - 40f, 600f));

    public override bool IsDebug => true;

    public override float Margin => 8f;

    // Opens the feed or closes it when it is open.
    public static void Toggle()
    {
        if (!Find.WindowStack.TryRemove(typeof(DevLogWindow))) Find.WindowStack.Add(new DevLogWindow());
    }

    // Within one row of the end of the rows shown: the position that follows new records.
    public static bool AtBottom(float scrollY, float viewportHeight, int rowCount) =>
        scrollY >= DevLogLayout.ContentHeight(rowCount) - viewportHeight - DevLogLayout.RowHeight;

    public override void DoWindowContents(Rect inRect)
    {
        var font = Text.Font;
        var anchor = Text.Anchor;
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleLeft;
        try
        {
            var boards = DevLog.Boards;
            var board = boards.FirstOrDefault(b => Is(b.Name));
            if (board is null && !Is(ActionsTab)) tab = FeedTab;
            var layout = DevLogLayout.Compute(inRect, Is(FeedTab) && selected is not null, detailHeight);
            DrawTabs(layout.Tabs, boards);
            if (Is(FeedTab)) DrawFeed(layout, inRect);
            else if (board is not null) DrawBoard(layout, board);
            else DrawActions(layout);
        }
        finally
        {
            Text.Font = font;
            Text.Anchor = anchor;
            GUI.color = Color.white;
        }
    }

    private static bool Is(string name) => string.Equals(tab, name, StringComparison.Ordinal);

    private static void DrawTabs(Rect rect, IReadOnlyList<DevBoardProvider> boards)
    {
        var x = rect.x;
        if (TabButton(ref x, rect, FeedTab, Is(FeedTab))) tab = FeedTab;
        foreach (var board in boards)
        {
            if (TabButton(ref x, rect, board.Name, Is(board.Name))) tab = board.Name;
        }
        if (TabButton(ref x, rect, ActionsTab, Is(ActionsTab))) tab = ActionsTab;
    }

    private static bool TabButton(ref float x, Rect row, string label, bool current)
    {
        Rect rect = new(x, row.y, Text.CalcSize(label).x + 16f, row.height);
        x = rect.xMax + 4f;
        if (current) DevGUI.DrawHighlightSelected(rect);
        return DevGUI.ButtonText(rect, label, TextAnchor.MiddleCenter);
    }

    private static bool Button(ref float x, Rect row, string label, string? tooltip = null)
    {
        Rect rect = new(x, row.y + ((row.height - ButtonHeight) / 2f), Text.CalcSize(label).x + 12f, ButtonHeight);
        x = rect.xMax + 4f;
        if (tooltip is not null) TooltipHandler.TipRegion(rect, tooltip);
        return DevGUI.ButtonText(rect, label, TextAnchor.MiddleCenter);
    }

    private static void Label(ref float x, Rect row, string text, Color? color = null)
    {
        var width = Text.CalcSize(text).x + 4f;
        GUI.color = color ?? Color.white;
        DevGUI.Label(new Rect(x, row.y, width, row.height), text);
        GUI.color = Color.white;
        x += width + 8f;
    }

    // ---- Feed

    private void DrawFeed(DevLogLayout layout, Rect inRect)
    {
        // The scroll position decides: at the bottom the view follows and the listing is pinned there once the
        // new rows are in; anywhere else the view pauses, so the rows and the position stay put.
        view.Follow = AtBottom(listScroll.y, layout.Listing.height, view.Rows.Count);
        view.Refresh();
        if (view.Follow) listScroll.y = Math.Max(0f, DevLogLayout.ContentHeight(view.Rows.Count) - layout.Listing.height);
        DrawToolbar(layout.Toolbar, layout.Listing.height);
        DrawFilter(layout.Filter);
        DrawListing(layout.Listing);
        if (selected is not null) DrawDetail(layout, inRect);
    }

    private static void JumpToNewest(float viewportHeight)
    {
        view.Follow = true;
        view.Refresh();
        listScroll.y = Math.Max(0f, DevLogLayout.ContentHeight(view.Rows.Count) - viewportHeight);
    }

    private static void DrawToolbar(Rect row, float viewportHeight)
    {
        var x = row.x;
        if (!view.Follow)
        {
            var missed = view.NewWhilePaused;
            if (Button(ref x, row, missed > 0 ? $"Jump to newest ({missed} new)" : "Jump to newest", "Scroll to the newest row and follow it."))
                JumpToNewest(viewportHeight);
        }
        if (Button(ref x, row, "Clear", "Forget the rows shown; the ring keeps recording."))
        {
            view.Clear();
            selected = null;
            listScroll = Vector2.zero;
        }
        if (Button(ref x, row, "Copy", "Copy the visible rows as text."))
            GUIUtility.systemCopyBuffer = DevLogExport.Text([], view.Rows.Select(r => r.Record));
        if (export is null && Button(ref x, row, "Export", "Write the whole ring under the registered header sections to the export folder and open it."))
            export = DevLogExport.Export(DateTime.UtcNow);
        CollectExport();
        var ring = DevLog.Enable();
        Label(ref x, row, $"ring {ring.Capacity.ToString(CultureInfo.InvariantCulture)}, dropped {ring.Dropped.ToString(CultureInfo.InvariantCulture)}, showing {view.Rows.Count.ToString(CultureInfo.InvariantCulture)}", Dim);
        if (lastExport is { } exported) Label(ref x, row, exported, Dim);
    }

    // The export runs on the thread pool; the window picks up its outcome on the game thread and opens the folder.
    private static void CollectExport()
    {
        if (export is not { IsCompleted: true } done) return;
        export = null;
        if (done.IsCompletedSuccessfully)
        {
            var path = done.Result;
            lastExport = "exported " + Path.GetFileName(path);
            DevLog.UI.Info($"diagnostic bundle written to {path}");
            if (Path.GetDirectoryName(path) is { } directory) Application.OpenURL(new Uri(directory).AbsoluteUri);
        }
        else
        {
            var error = done.Exception?.GetBaseException().Message ?? "cancelled";
            lastExport = "export failed: " + error;
            DevLog.UI.Warning($"could not write the diagnostic bundle: {error}");
        }
    }

    private static void DrawFilter(Rect row)
    {
        var x = row.x;
        if (Button(ref x, row, "Level: " + view.MinLevel, "The lowest level the view shows."))
        {
            Find.WindowStack.Add(new FloatMenu([.. Enum.GetValues<LogLevel>().Where(level => level != LogLevel.Off).Select(level => new FloatMenuOption(level.ToString(), () => view.MinLevel = level))]));
        }
        foreach (var category in DevLog.Categories.OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            Rect chip = new(x, row.y + ((row.height - ButtonHeight) / 2f), Text.CalcSize(category.Name).x + 12f, ButtonHeight);
            x = chip.xMax + 4f;
            var hidden = view.IsHidden(category.Name);
            GUI.color = hidden ? Dim : Color.white;
            if (DevGUI.ButtonText(chip, category.Name, TextAnchor.MiddleCenter)) view.ToggleCategory(category.Name);
            GUI.color = Color.white;
            TooltipHandler.TipRegion(chip, $"Captures {category.MinLevel} and above. Click to show or hide; right-click for more.");
            if (Event.current.type == EventType.MouseDown && Event.current.button == 1 && Mouse.IsOver(chip))
            {
                Event.current.Use();
                Find.WindowStack.Add(new FloatMenu(CategoryMenu(category)));
            }
        }
        x += 8f;
        DevGUI.Label(new Rect(x, row.y, 44f, row.height), "Search");
        x += 46f;
        view.Search = DevGUI.TextField(new Rect(x, row.y + ((row.height - ButtonHeight) / 2f), Math.Max(80f, row.xMax - x), ButtonHeight), view.Search);
    }

    private static List<FloatMenuOption> CategoryMenu(TraceCategory category)
    {
        List<FloatMenuOption> options =
        [
            new FloatMenuOption("Only this", () => view.Only(category.Name, DevLog.Categories.Select(c => c.Name))),
            new FloatMenuOption("Show all", view.ShowAllCategories),
        ];
        foreach (var level in Enum.GetValues<LogLevel>())
        {
            var chosen = level;
            var label = chosen == LogLevel.Off ? "Capture nothing" : $"Capture {chosen} and above";
            options.Add(new FloatMenuOption(label + (category.MinLevel == chosen ? " (current)" : ""), () => category.MinLevel = chosen));
        }
        return options;
    }

    private static void DrawListing(Rect listing)
    {
        // The row list is read once here; a click that changes it (a fold) is applied after the loop.
        var rows = view.Rows;
        var rowCount = rows.Count;
        var content = DevLogLayout.ContentHeight(rowCount);
        Rect viewRect = new(0f, 0f, listing.width - DevLogLayout.ScrollbarWidth, Math.Max(content, listing.height));
        var wrap = Text.WordWrap;
        Text.WordWrap = false;
        DevGUI.BeginScrollView(listing, ref listScroll, viewRect);
        var (first, count) = DevLogLayout.VisibleRows(listScroll.y, listing.height, rowCount);
        var last = Math.Min(first + count, Math.Min(rowCount, rows.Count));
        for (var i = first; i < last; i++) DrawRow(DevLogLayout.RowRect(listing, i), rows[i], i % 2 == 1);
        DevGUI.EndScrollView();
        Text.WordWrap = wrap;
        if (foldRequest != 0)
        {
            view.ToggleFold(foldRequest);
            foldRequest = 0;
        }
        if (truncated.Count > 4096) truncated.Clear();
    }

    private static void DrawRow(Rect rect, DevLogRow row, bool alternate)
    {
        var record = row.Record;
        if (ReferenceEquals(record, selected)) DevGUI.DrawRect(rect, SelectedRow);
        else if (alternate) DevGUI.DrawRect(rect, AltRow);
        DevGUI.DrawHighlightIfMouseover(rect);

        var isSpan = record.Kind == TraceKind.SpanStart;
        var columns = DevLogColumns.Compute(rect, row.Depth, isSpan);
        GUI.color = Dim;
        DevGUI.Label(columns.Time, record.UtcTime.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture));
        DevGUI.Label(columns.Tick, record.Tick < 0 ? "" : record.Tick.ToString(CultureInfo.InvariantCulture));
        DevGUI.Label(columns.Thread, "T" + record.ThreadId.ToString(CultureInfo.InvariantCulture) + (record.MainThread ? "*" : ""));
        DevGUI.Label(columns.Category, record.Category.Name);
        GUI.color = LevelColor(record.Level);
        DevGUI.Label(columns.Level, record.Level.ToString());
        if (isSpan)
        {
            GUI.color = Color.white;
            if (DevGUI.ButtonText(columns.Fold, row.Folded ? "+" : "-", TextAnchor.MiddleCenter)) foldRequest = record.SpanId;
            GUI.color = row.End is null ? OpenSpan : row.End.Kind == TraceKind.SpanFail ? Failed : LevelColor(record.Level);
            DevGUI.Label(columns.Message, SpanLine(row).Truncate(columns.Message.width, truncated));
        }
        else
        {
            GUI.color = record.Kind == TraceKind.SpanFail ? Failed : LevelColor(record.Level);
            DevGUI.Label(columns.Message, OneLine(record.Message).Truncate(columns.Message.width, truncated));
        }
        GUI.color = Color.white;
        if (DevGUI.ButtonInvisible(columns.Message) || DevGUI.ButtonInvisible(columns.Time))
        {
            selected = ReferenceEquals(record, selected) ? null : record;
            detailScroll = Vector2.zero;
        }
    }

    private static string SpanLine(DevLogRow row)
    {
        var text = OneLine(row.Record.Message);
        if (row.End is null) return text + "  …";
        var mark = row.End.Kind == TraceKind.SpanFail ? "  !  " : "  ";
        return text + mark + DevLogExport.Duration(row.End.Duration);
    }

    // The first line, with how many more the detail pane holds.
    private static string OneLine(string message)
    {
        var newline = message.IndexOf('\n', StringComparison.Ordinal);
        if (newline < 0) return message;
        var more = message.AsSpan(newline).Count('\n');
        return $"{message[..newline]}  (+{more.ToString(CultureInfo.InvariantCulture)} line{(more == 1 ? "" : "s")})";
    }

    private static Color LevelColor(LogLevel level) => level switch
    {
        LogLevel.Trace => new Color(0.6f, 0.6f, 0.6f),
        LogLevel.Debug => new Color(0.8f, 0.8f, 0.8f),
        LogLevel.Warning => new Color(1f, 0.85f, 0.4f),
        LogLevel.Error => Failed,
        _ => Color.white,
    };

    private void DrawDetail(DevLogLayout layout, Rect inRect)
    {
        var record = selected!;
        var border = layout.DetailBorder;
        DevGUI.DrawRect(border, Border);
        if (Mouse.IsOver(border)) DevGUI.DrawHighlight(border);
        if (Event.current.type == EventType.MouseDown && Mouse.IsOver(border))
        {
            borderDragging = true;
            Event.current.Use();
        }
        if (borderDragging) detailHeight = DevLogLayout.ClampDetail(inRect.yMax - Event.current.mousePosition.y - (DevLogLayout.DetailBorderHeight / 2f), inRect, layout.Listing.y);
        if (Event.current.rawType == EventType.MouseUp) borderDragging = false;

        var detail = layout.Detail;
        DevGUI.DrawRect(detail, DetailBackground);
        Rect copy = new(detail.xMax - 60f, detail.y + 2f, 56f, ButtonHeight);
        if (DevGUI.ButtonText(copy, "Copy", TextAnchor.MiddleCenter)) GUIUtility.systemCopyBuffer = Detail(record);
        Rect text = new(detail.x, detail.y, detail.width - 64f, detail.height);
        _ = DevGUI.TextAreaScrollable(text, Detail(record), ref detailScroll, readOnly: true);
    }

    private static string Detail(TraceRecord record)
    {
        var lines = new List<string>
        {
            $"seq {record.Seq}  {record.UtcTime:yyyy-MM-dd HH:mm:ss.fff}Z  tick {record.Tick}  thread {record.ThreadId}{(record.MainThread ? " (game thread)" : "")}",
            $"{record.Category.Name}  {record.Level}  {record.Kind}" + (record.SpanId != 0 ? $"  span {record.SpanId}" : "") + (record.ParentSpanId != 0 ? $"  parent {record.ParentSpanId}" : "") + (record.DurationTicks != 0 ? "  " + DevLogExport.Duration(record.Duration) : ""),
        };
        if (record.Fields is { Count: > 0 } fields) lines.Add(string.Join("  ", fields.Select(f => $"{f.Key}={f.Value}")));
        lines.Add("");
        lines.Add(record.Message);
        return string.Join('\n', lines);
    }

    // ---- Boards

    private static void DrawBoard(DevLogLayout layout, DevBoardProvider provider)
    {
        var board = provider.Read();
        var x = layout.Toolbar.x;
        Label(ref x, layout.Toolbar, board.Status, Dim);

        Rect area = new(layout.Filter.x, layout.Filter.y, layout.Filter.width, layout.Listing.yMax - layout.Filter.y);
        var rowCount = 3 + Math.Max(1, board.InFlight.Count) + Math.Max(1, board.Queued.Count) + Math.Max(1, board.History.Count);
        Rect viewRect = new(0f, 0f, area.width - DevLogLayout.ScrollbarWidth, Math.Max(area.height, rowCount * DevLogLayout.RowHeight));
        DevGUI.BeginScrollView(area, ref boardScroll, viewRect);
        var y = 0f;
        var cancel = provider.Cancel;
        BoardHeading(ref y, viewRect.width, "In flight");
        if (board.InFlight.Count == 0) BoardText(ref y, viewRect.width, "nothing running", Dim);
        foreach (var row in board.InFlight) BoardRow(ref y, viewRect.width, row, cancel);
        BoardHeading(ref y, viewRect.width, "Queued");
        if (board.Queued.Count == 0) BoardText(ref y, viewRect.width, "empty", Dim);
        foreach (var row in board.Queued) BoardRow(ref y, viewRect.width, row, cancel);
        BoardHeading(ref y, viewRect.width, "History (newest first)");
        if (board.History.Count == 0) BoardText(ref y, viewRect.width, "none yet", Dim);
        foreach (var row in board.History) BoardRow(ref y, viewRect.width, row, cancel: null);
        DevGUI.EndScrollView();
    }

    // ---- Actions

    private const float ActionButtonWidth = 220f;
    private const float ActionRowHeight = 24f;

    private static void DrawActions(DevLogLayout layout)
    {
        var groups = DevActions.Groups;
        var x = layout.Toolbar.x;
        Label(ref x, layout.Toolbar, $"{groups.Sum(g => g.Actions.Count)} actions in {groups.Count} categories; each runs on the game thread and reports to the feed under DevActions", Dim);
        x = layout.Filter.x;
        DevGUI.Label(new Rect(x, layout.Filter.y, 44f, layout.Filter.height), "Search");
        x += 46f;
        actionSearch = DevGUI.TextField(new Rect(x, layout.Filter.y + ((layout.Filter.height - ButtonHeight) / 2f), Math.Max(80f, layout.Filter.xMax - x), ButtonHeight), actionSearch);

        var shown = groups.Select(g => (g.Category, Actions: g.Actions.Where(a => a.Matches(actionSearch)).ToList())).Where(g => g.Actions.Count > 0).ToList();
        var rowCount = shown.Sum(g => 1 + g.Actions.Count);
        Rect viewRect = new(0f, 0f, layout.Listing.width - DevLogLayout.ScrollbarWidth, Math.Max(layout.Listing.height, (rowCount * ActionRowHeight) + (shown.Count * 4f)));
        DevGUI.BeginScrollView(layout.Listing, ref actionsScroll, viewRect);
        var y = 0f;
        if (shown.Count == 0) BoardText(ref y, viewRect.width, groups.Count == 0 ? "nothing registered" : "nothing matches", Dim);
        foreach (var (category, actions) in shown)
        {
            y += 4f;
            GUI.color = Color.white;
            DevGUI.Label(new Rect(4f, y, viewRect.width, ActionRowHeight), category);
            y += ActionRowHeight;
            foreach (var action in actions) ActionRow(ref y, viewRect.width, action);
        }
        DevGUI.EndScrollView();
    }

    private static void ActionRow(ref float y, float width, DevAction action)
    {
        Rect rect = new(16f, y, width - 16f, ActionRowHeight);
        DevGUI.DrawHighlightIfMouseover(rect);
        var enabled = action.IsEnabled();
        Rect button = new(rect.x, rect.y + 1f, ActionButtonWidth, ActionRowHeight - 2f);
        GUI.color = enabled ? Color.white : Dim;
        if (DevGUI.ButtonText(button, action.Label, TextAnchor.MiddleCenter) && enabled) _ = DevActions.Run(action);
        var x = button.xMax + 8f;
        GUI.color = Dim;
        var status = action.StatusText();
        if (status.Length > 0)
        {
            var statusWidth = Math.Min(Text.CalcSize(status).x + 4f, rect.xMax - x);
            DevGUI.Label(new Rect(x, rect.y, statusWidth, rect.height), status.Truncate(statusWidth, truncated));
            x += statusWidth + 12f;
        }
        if (DevActions.RecentOutcome(action) is { } outcome)
        {
            GUI.color = outcome.Failed ? Failed : Color.white;
            DevGUI.Label(new Rect(x, rect.y, Math.Max(0f, rect.xMax - x), rect.height), outcome.Message.Truncate(Math.Max(0f, rect.xMax - x), truncated));
        }
        GUI.color = Color.white;
        y += ActionRowHeight;
    }

    private static void BoardHeading(ref float y, float width, string text)
    {
        y += 4f;
        GUI.color = Color.white;
        DevGUI.Label(new Rect(4f, y, width, DevLogLayout.RowHeight), text);
        y += DevLogLayout.RowHeight;
    }

    private static void BoardText(ref float y, float width, string text, Color color)
    {
        GUI.color = color;
        DevGUI.Label(new Rect(16f, y, width, DevLogLayout.RowHeight), text);
        GUI.color = Color.white;
        y += DevLogLayout.RowHeight;
    }

    private static void BoardRow(ref float y, float width, DevBoardRow row, Action<string>? cancel)
    {
        Rect rect = new(16f, y, width - 16f, DevLogLayout.RowHeight);
        DevGUI.DrawHighlightIfMouseover(rect);
        var x = rect.x;
        GUI.color = Dim;
        Cell(ref x, rect, 46f, "#" + row.Id);
        GUI.color = Color.white;
        Cell(ref x, rect, 110f, row.Kind);
        Cell(ref x, rect, 200f, row.Subject);
        // the whole subject and summary on hover: a row is one line, and a memory runs to 600 characters
        if (row.Summary.Length > 0 || row.Subject.Length > 0) TooltipHandler.TipRegion(rect, RowTip(row));
        GUI.color = Dim;
        if (row.Outcome != DevBoardOutcome.Pending)
        {
            Cell(ref x, rect, 70f, row.Duration);
            GUI.color = row.Outcome switch { DevBoardOutcome.Ok => Color.white, DevBoardOutcome.Cancelled => Cancelled, _ => Failed };
            Cell(ref x, rect, 70f, row.Outcome.ToString());
            GUI.color = Color.white;
            Cell(ref x, rect, Math.Max(0f, rect.xMax - x), row.Summary);
        }
        else
        {
            Cell(ref x, rect, 150f, row.Time);
            Cell(ref x, rect, 90f, row.Duration);
            GUI.color = Color.white;
            if (cancel is not null && DevGUI.ButtonText(new Rect(x, rect.y, 60f, rect.height), "Cancel", TextAnchor.MiddleCenter)) cancel(row.Id);
        }
        GUI.color = Color.white;
        y += DevLogLayout.RowHeight;
    }

    // A cell keeps the feed's rule: the first line truncated to the column, with how many more lines there are.
    private static void Cell(ref float x, Rect row, float width, string text)
    {
        DevGUI.Label(new Rect(x, row.y, width, row.height), OneLine(text).Truncate(width, truncated));
        x += width + 4f;
    }

    private static string RowTip(DevBoardRow row) => row.Summary.Length == 0 ? row.Subject : $"{row.Kind}: {row.Subject}\n\n{row.Summary}";
}
