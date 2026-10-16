namespace AICore.Diagnostics;

public enum DevBoardOutcome
{
    Pending,
    Ok,
    Cancelled,
    Failed,
}

// One row of a board: a queued or running item (Outcome Pending, Time its queued or sent time, Duration how long it
// has waited or run) or a finished one (Time its finish, Duration how long it took, Summary its result).
public sealed record DevBoardRow(string Id, string Kind, string Subject, string Time, string Duration, DevBoardOutcome Outcome, string Summary);

// What a board tab shows: the waiting rows in order, the running ones in the order they started, the finished ones
// newest first, and a status line for the toolbar.
public sealed record DevBoard(IReadOnlyList<DevBoardRow> Queued, IReadOnlyList<DevBoardRow> InFlight, IReadOnlyList<DevBoardRow> History, string Status)
{
    public static DevBoard Empty { get; } = new([], [], [], "");
}

// A board a mod registers: the window reads it each frame it draws the tab and sends a Cancel click to cancel.
public sealed record DevBoardProvider(string Name, Func<DevBoard> Read, Action<string>? Cancel);

// One titled block of lines a mod adds to the export's header.
public sealed record DevBundleSection(string Title, Func<IEnumerable<string>> Lines);
