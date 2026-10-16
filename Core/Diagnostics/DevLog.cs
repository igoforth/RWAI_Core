using System.Collections.Concurrent;

namespace AICore.Diagnostics;

// The feed: the categories the mods write under, the ring that holds the records once the feed is enabled, the
// environment stamped on every record, and the registrations the window and the export draw from. Nothing here
// names a mod type: a mod enables the feed (a Debug build does at startup), publishes the game tick and the game
// thread's id, registers its categories, boards, bundle sections and export folder, and the feed shows them.
// Until Enable runs there is no ring and every category sits at Off, so a Release build writes nothing.
public static class DevLog
{
    private static readonly Lock gate = new();
    private static readonly ConcurrentDictionary<string, TraceCategory> categories = new(StringComparer.Ordinal);
    private static readonly List<DevBoardProvider> boards = [];
    private static readonly List<DevBundleSection> sections = [];
    private static TraceRing? ring;
    private static Func<string>? exportFolder;

    public static TraceCategory Runtime { get; } = Category("Runtime");
    public static TraceCategory Process { get; } = Category("Process");
    public static TraceCategory Rpc { get; } = Category("Rpc");
    public static TraceCategory Ledger { get; } = Category("Ledger");
    public static TraceCategory Perception { get; } = Category("Perception");
    public static TraceCategory UI { get; } = Category("UI");
    public static TraceCategory Server { get; } = Category("Server");
    public static TraceCategory Harmony { get; } = Category("Harmony");
    public static TraceCategory Actions { get; } = Category("DevActions");

    // The ring, once the feed is enabled.
    public static TraceRing? Ring => ring;

    public static bool Enabled => ring is not null;

    // Every category registered so far, for the window's filter row.
    public static IReadOnlyCollection<TraceCategory> Categories => [.. categories.Values];

    // The boards the window shows as tabs beside the feed, in registration order.
    public static IReadOnlyList<DevBoardProvider> Boards
    {
        get
        {
            lock (gate) return [.. boards];
        }
    }

    // The header sections the export writes before the records, in registration order.
    public static IReadOnlyList<DevBundleSection> BundleSections
    {
        get
        {
            lock (gate) return [.. sections];
        }
    }

    // Where the export writes; null until a mod registers one.
    public static Func<string>? ExportFolder
    {
        get
        {
            lock (gate) return exportFolder;
        }
    }

    // The game tick records are stamped with; the mod sets it each frame, -1 outside a game.
    public static int Tick
    {
        get => ring?.Tick ?? -1;
        set
        {
            if (ring is { } r) r.Tick = value;
        }
    }

    // The game thread's managed id; the mod sets it from the first frame.
    public static int MainThreadId
    {
        get => ring?.MainThreadId ?? -1;
        set
        {
            if (ring is { } r) r.MainThreadId = value;
        }
    }

    // Allocates the ring and opens every category at its default capture level; the same ring every time after.
    public static TraceRing Enable(int capacity = TraceRing.DefaultCapacity)
    {
        lock (gate)
        {
            if (ring is { } existing) return existing;
            var created = new TraceRing(capacity);
            ring = created;
            foreach (var category in categories.Values) Open(category, created);
            return created;
        }
    }

    // The category of that name, created on first use; the same instance every time after.
    public static TraceCategory Category(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return categories.GetOrAdd(name, static n =>
        {
            var category = new TraceCategory(n);
            if (ring is { } r) Open(category, r);
            return category;
        });
    }

    public static DevRegistration RegisterBoard(string name, Func<DevBoard> read, Action<string>? cancel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(read);
        var provider = new DevBoardProvider(name, read, cancel);
        lock (gate) boards.Add(provider);
        return new DevRegistration(() =>
        {
            lock (gate) _ = boards.Remove(provider);
        });
    }

    public static DevRegistration RegisterBundleSection(string title, Func<IEnumerable<string>> lines)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(lines);
        var section = new DevBundleSection(title, lines);
        lock (gate) sections.Add(section);
        return new DevRegistration(() =>
        {
            lock (gate) _ = sections.Remove(section);
        });
    }

    // The folder the export writes into; the newest registration wins, and its removal restores the previous one.
    public static DevRegistration RegisterExportFolder(Func<string> folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Func<string>? previous;
        lock (gate)
        {
            previous = exportFolder;
            exportFolder = folder;
        }
        return new DevRegistration(() =>
        {
            lock (gate)
            {
                if (ReferenceEquals(exportFolder, folder)) exportFolder = previous;
            }
        });
    }

    private static void Open(TraceCategory category, TraceRing target)
    {
        category.Ring = target;
        if (category.MinLevel == LogLevel.Off) category.MinLevel = TraceCategory.DefaultMinLevel;
    }
}

// A registration's handle: dispose it to take the board, section or folder back.
public sealed class DevRegistration(Action remove) : IDisposable
{
    private Action? remove = remove;

    public void Dispose()
    {
        var action = Interlocked.Exchange(ref remove, null);
        action?.Invoke();
    }
}
