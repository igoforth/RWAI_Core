using System.Runtime.CompilerServices;
using System.Text;

namespace AICore.Diagnostics;

// The level an interpolated message is written at, as a type so the handler can read it in its constructor.
public interface ITraceLevel
{
    static abstract LogLevel Level { get; }
}

#pragma warning disable CA1716 // the marker is named after the level it stands for; Error is a keyword only in Visual Basic
public static class Levels
{
    public readonly record struct Trace : ITraceLevel
    {
        public static LogLevel Level => LogLevel.Trace;
    }

    public readonly record struct Debug : ITraceLevel
    {
        public static LogLevel Level => LogLevel.Debug;
    }

    public readonly record struct Info : ITraceLevel
    {
        public static LogLevel Level => LogLevel.Info;
    }

    public readonly record struct Warning : ITraceLevel
    {
        public static LogLevel Level => LogLevel.Warning;
    }

    public readonly record struct Error : ITraceLevel
    {
        public static LogLevel Level => LogLevel.Error;
    }
}
#pragma warning restore CA1716

// The interpolated string handler behind TraceCategory.Trace/Debug/Info/Warning/Error. Its constructor asks the
// category whether the level is captured; when it is not, the compiler skips every AppendLiteral and AppendFormatted
// call, so a message below the capture level costs one level check and no formatting, boxing or allocation. When
// it is, the pieces go into a thread-cached StringBuilder through TraceFormat, invariant-culture and length-capped.
[InterpolatedStringHandler]
public ref struct TraceMessage<TLevel> where TLevel : struct, ITraceLevel
{
    private StringBuilder? builder;

    public TraceMessage(int literalLength, int formattedCount, TraceCategory category, out bool shouldAppend)
    {
        ArgumentNullException.ThrowIfNull(category);
        shouldAppend = category.IsEnabled(TLevel.Level);
        builder = shouldAppend ? TraceFormat.Rent() : null;
    }

    public readonly bool Enabled => builder is not null;

    public readonly void AppendLiteral(string value) => builder!.Append(value);

    public readonly void AppendFormatted(string? value) => TraceFormat.Append(builder!, value);

    public readonly void AppendFormatted(ReadOnlySpan<char> value) => builder!.Append(value);

    public readonly void AppendFormatted<T>(T value) => TraceFormat.Append(builder!, value);

    public readonly void AppendFormatted<T>(T value, string? format) => TraceFormat.Append(builder!, value, format);

    // Takes the text and returns the builder to the cache; the handler is spent afterwards.
    public string ToStringAndClear()
    {
        var text = TraceFormat.Return(builder!);
        builder = null;
        return text;
    }
}
