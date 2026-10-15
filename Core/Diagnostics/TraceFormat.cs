using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace AICore.Diagnostics;

// How a value becomes feed text, on the calling thread, culture-invariant and bounded: a string interpolated into
// a message is cut at MaxText (a path or a server line survives), a value's own text and a string inside a
// collection at MaxString,
// a collection shows its first MaxItems elements and its count down to MaxDepth, an exception its type, message,
// first MaxFrames frames and inner exceptions, and a type without its own ToString prints as Name#hash. Only
// counted collections are walked, never a lazy enumerable, which could run a query. A formatter that throws
// prints <format error: Type> instead of failing the traced code.
public static class TraceFormat
{
    public const int MaxString = 200;
    public const int MaxText = 2000;
    public const int MaxItems = 8;
    public const int MaxDepth = 2;
    public const int MaxFrames = 6;
    private const int MaxBuilderRetained = 4096;
    private const int MaxReentry = 4;

    private static readonly string[] SecretKeys = ["token", "key", "password", "authorization", "secret"];
    private static readonly ConcurrentDictionary<Type, bool> OverridesToString = new();

    [ThreadStatic]
    private static StringBuilder? cachedBuilder;

    [ThreadStatic]
    private static int reentry;

    internal static StringBuilder Rent()
    {
        var builder = cachedBuilder;
        if (builder is null) return new StringBuilder();
        cachedBuilder = null;
        return builder;
    }

    internal static string Return(StringBuilder builder)
    {
        var text = builder.ToString();
        if (builder.Capacity <= MaxBuilderRetained)
        {
            _ = builder.Clear();
            cachedBuilder = builder;
        }
        return text;
    }

    // The feed text of one value, as the message handler would write it.
    public static string Value<T>(T value, string? format = null)
    {
        var builder = Rent();
        Append(builder, value, format);
        return Return(builder);
    }

    // A value that must not reach the feed: its length is all that is recorded.
    public static string Secret(string? value) => value is null ? "null" : $"«redacted:{value.Length.ToString(CultureInfo.InvariantCulture)} chars»";

    // A field whose key names a credential has its value replaced.
    public static bool IsSecretKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var secret in SecretKeys)
        {
            if (key.Contains(secret, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static IReadOnlyList<TraceField>? Redacted(IReadOnlyList<TraceField>? fields)
    {
        if (fields is null || fields.Count == 0) return null;
        TraceField[]? copy = null;
        for (var i = 0; i < fields.Count; i++)
        {
            if (!IsSecretKey(fields[i].Key)) continue;
            copy ??= [.. fields];
            copy[i] = new TraceField(fields[i].Key, Secret(fields[i].Value));
        }
        return copy ?? fields;
    }

    public static void Append(StringBuilder builder, string? value)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (value is null)
        {
            _ = builder.Append("null");
            return;
        }
        AppendClipped(builder, value, MaxText);
    }

    public static void Append<T>(StringBuilder builder, T value, string? format = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (reentry >= MaxReentry)
        {
            AppendReference(builder, value);
            return;
        }
        reentry++;
        try
        {
            AppendValue(builder, value, format, depth: 0);
        }
        finally
        {
            reentry--;
        }
    }

    // Type, message, the first frames and the inner exceptions, one line each.
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var builder = Rent();
        AppendException(builder, exception, depth: 0);
        return Return(builder);
    }

    private static void AppendValue<T>(StringBuilder builder, T value, string? format, int depth)
    {
        var start = builder.Length;
        try
        {
            AppendUnguarded(builder, value, format, depth);
        }
        catch (Exception ex)
        {
            _ = builder.Length = start;
            _ = builder.Append("<format error: ").Append(ex.GetType().Name).Append('>');
        }
    }

    private static void AppendUnguarded<T>(StringBuilder builder, T value, string? format, int depth)
    {
        switch (value)
        {
            case null:
                _ = builder.Append("null");
                break;
            case string text:
                if (depth == 0) AppendClipped(builder, text, MaxText);
                else AppendQuoted(builder, text);
                break;
            case bool flag:
                _ = builder.Append(flag ? "true" : "false");
                break;
            case Enum:
                _ = builder.Append(value.ToString());
                break;
            case Uri uri:
                AppendClipped(builder, uri.IsAbsoluteUri ? uri.GetLeftPart(UriPartial.Path) : uri.OriginalString);
                break;
            case ISpanFormattable spanFormattable:
                AppendSpanFormattable(builder, spanFormattable, format);
                break;
            case IFormattable formattable:
                AppendClipped(builder, formattable.ToString(format, CultureInfo.InvariantCulture));
                break;
            case Exception exception:
                AppendException(builder, exception, depth: 0);
                break;
            case ICollection collection:
                AppendCollection(builder, collection, depth);
                break;
            default:
                if (OverridesToString.GetOrAdd(value.GetType(), static type => type.GetMethod(nameof(ToString), Type.EmptyTypes)?.DeclaringType != typeof(object)))
                    AppendClipped(builder, value.ToString() ?? "null");
                else
                    AppendReference(builder, value);
                break;
        }
    }

    private static void AppendSpanFormattable(StringBuilder builder, ISpanFormattable value, string? format)
    {
        Span<char> buffer = stackalloc char[128];
        if (value.TryFormat(buffer, out var written, format, CultureInfo.InvariantCulture))
            _ = builder.Append(buffer[..written]);
        else
            AppendClipped(builder, value.ToString(format, CultureInfo.InvariantCulture));
    }

    private static void AppendCollection(StringBuilder builder, ICollection collection, int depth)
    {
        var count = collection.Count;
        if (depth >= MaxDepth)
        {
            _ = builder.Append(collection.GetType().Name).Append('[').Append(count).Append(']');
            return;
        }
        _ = builder.Append('[');
        var shown = 0;
        foreach (var item in collection)
        {
            if (shown == MaxItems) break;
            if (shown > 0) _ = builder.Append(", ");
            AppendValue(builder, item, null, depth + 1);
            shown++;
        }
        if (count > shown) _ = builder.Append(", …(+").Append(count - shown).Append(')');
        _ = builder.Append(']');
    }

    private static void AppendException(StringBuilder builder, Exception exception, int depth)
    {
        _ = builder.Append(exception.GetType().Name).Append(": ");
        AppendClipped(builder, exception.Message);
        var trace = exception.StackTrace;
        if (!string.IsNullOrEmpty(trace))
        {
            var frames = 0;
            foreach (var line in trace.AsSpan().EnumerateLines())
            {
                if (frames == MaxFrames)
                {
                    _ = builder.Append("\n   …");
                    break;
                }
                var frame = line.Trim();
                if (frame.IsEmpty) continue;
                _ = builder.Append("\n   ").Append(frame);
                frames++;
            }
        }
        if (exception.InnerException is { } inner && depth < MaxDepth)
        {
            _ = builder.Append("\n<- ");
            AppendException(builder, inner, depth + 1);
        }
    }

    private static void AppendReference<T>(StringBuilder builder, T value) =>
        _ = value is null
            ? builder.Append("null")
            : builder.Append(value.GetType().Name).Append('#').Append(value.GetHashCode().ToString("x", CultureInfo.InvariantCulture));

    private static void AppendClipped(StringBuilder builder, string text, int limit = MaxString)
    {
        if (text.Length <= limit)
        {
            _ = builder.Append(text);
            return;
        }
        _ = builder.Append(text.AsSpan(0, limit)).Append("…(+").Append(text.Length - limit).Append(')');
    }

    private static void AppendQuoted(StringBuilder builder, string text)
    {
        _ = builder.Append('"');
        var shown = Math.Min(text.Length, MaxString);
        foreach (var c in text.AsSpan(0, shown))
        {
            _ = c switch
            {
                '\n' => builder.Append("\\n"),
                '\r' => builder.Append("\\r"),
                '\t' => builder.Append("\\t"),
                '"' => builder.Append("\\\""),
                '\\' => builder.Append("\\\\"),
                _ => builder.Append(c),
            };
        }
        _ = builder.Append('"');
        if (text.Length > shown) _ = builder.Append("…(+").Append(text.Length - shown).Append(')');
    }
}
