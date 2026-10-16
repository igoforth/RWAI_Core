using System.Text.Json;

namespace AICore.Bridge;

// How many items a reply returned and where the next page starts, in the host's own page shape.
public sealed record PageInfo(int Offset, int Returned, int Total, int? NextOffset);

// A page of a list under a character budget, the way the bridge pages its own list results for an agent: items
// from the offset while their serialized size fits (always at least one), with the next offset when more remain.
public static class BridgePaging
{
    public const int DefaultMaxChars = 30000;
    public const int DefaultLimit = 200;

    public static (IReadOnlyList<object> Items, PageInfo Page) Take<T>(IReadOnlyList<T> items, int offset, int limit, Func<T, object> project, int maxChars = DefaultMaxChars)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(project);
        var start = Math.Clamp(offset, 0, items.Count);
        var most = limit <= 0 ? DefaultLimit : limit;
        var budget = maxChars <= 0 ? DefaultMaxChars : maxChars;
        var result = new List<object>();
        var used = 0;
        var index = start;
        for (; index < items.Count && result.Count < most; index++)
        {
            var projected = project(items[index]);
            var size = JsonSerializer.Serialize(projected).Length + 1;
            if (result.Count > 0 && used + size > budget) break;
            used += size;
            result.Add(projected);
        }
        return (result, new PageInfo(start, result.Count, items.Count, index < items.Count ? index : null));
    }
}
