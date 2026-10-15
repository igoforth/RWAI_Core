using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace AICore.Diagnostics;

// One area of the code (Rpc, Ledger, ...) with its own capture level. A write below MinLevel costs the level check
// and nothing else: the interpolated message is never built. Trace and Debug writes compile away without the
// DEVLOG symbol, so a Release build pays nothing for them at all.
public sealed class TraceCategory(string name, TraceRing ring, LogLevel? minLevel = null)
{
    private int minLevel = (int)(minLevel ?? DefaultMinLevel);

    // Where a category starts: everything in a DEVLOG build, Info and above otherwise, which is all that is
    // written there anyway.
#if DEVLOG
    public static LogLevel DefaultMinLevel => LogLevel.Trace;
#else
    public static LogLevel DefaultMinLevel => LogLevel.Info;
#endif

    public string Name { get; } = name ?? throw new ArgumentNullException(nameof(name));

    public TraceRing Ring { get; } = ring ?? throw new ArgumentNullException(nameof(ring));

    // The capture level: records below it are never written. The feed window changes it.
    public LogLevel MinLevel
    {
        get => (LogLevel)Volatile.Read(ref minLevel);
        set => Volatile.Write(ref minLevel, (int)value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsEnabled(LogLevel level) => (int)level >= Volatile.Read(ref minLevel);

    [Conditional("DEVLOG")]
    public void Trace([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Trace> message) => Publish(LogLevel.Trace, ref message, null);

    [Conditional("DEVLOG")]
    public void Trace([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Trace> message, params ReadOnlySpan<TraceField> fields) => Publish(LogLevel.Trace, ref message, fields.ToArray());

    [Conditional("DEVLOG")]
    public void Debug([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Debug> message) => Publish(LogLevel.Debug, ref message, null);

    [Conditional("DEVLOG")]
    public void Debug([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Debug> message, params ReadOnlySpan<TraceField> fields) => Publish(LogLevel.Debug, ref message, fields.ToArray());

    public void Info([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Info> message) => Publish(LogLevel.Info, ref message, null);

    public void Info([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Info> message, params ReadOnlySpan<TraceField> fields) => Publish(LogLevel.Info, ref message, fields.ToArray());

    public void Warning([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Warning> message) => Publish(LogLevel.Warning, ref message, null);

    public void Warning([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Warning> message, params ReadOnlySpan<TraceField> fields) => Publish(LogLevel.Warning, ref message, fields.ToArray());

    public void Error([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Error> message) => Publish(LogLevel.Error, ref message, null);

    public void Error([InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Error> message, params ReadOnlySpan<TraceField> fields) => Publish(LogLevel.Error, ref message, fields.ToArray());

    // A span of the calling method at Debug level, named Type.Member from the caller's file and member, with the
    // interpolated arguments; see TraceSpan. Below the capture level it is `default` and costs the level check.
    public TraceSpan Method(
        [InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Debug> args,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "") =>
        args.Enabled ? TraceSpan.Start(this, LogLevel.Debug, SpanName(member, file, args.ToStringAndClear())) : default;

    // The same at Info level, for the operations a Release build's feed should still show: a job send, a server
    // start or stop.
    public TraceSpan Operation(
        [InterpolatedStringHandlerArgument("")] ref TraceMessage<Levels.Info> args,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "") =>
        args.Enabled ? TraceSpan.Start(this, LogLevel.Info, SpanName(member, file, args.ToStringAndClear())) : default;

    private static string SpanName(string member, string file, string args)
    {
        var type = Path.GetFileNameWithoutExtension(file);
        return type.Length == 0 ? $"{member}({args})" : $"{type}.{member}({args})";
    }

    // A message formatted by the caller (ModLog's lines, the server's lines). Returns the record's seq, 0 when the
    // level is below the capture level.
    public long Write(LogLevel level, string message, IReadOnlyList<TraceField>? fields = null, TraceKind kind = TraceKind.Message)
    {
        if (!IsEnabled(level)) return 0;
        return Ring.Write(this, level, kind, message, parentSpanId: TraceSpan.Current, fields: TraceFormat.Redacted(fields));
    }

    private void Publish<TLevel>(LogLevel level, ref TraceMessage<TLevel> message, TraceField[]? fields) where TLevel : struct, ITraceLevel
    {
        if (!message.Enabled) return;
        _ = Ring.Write(this, level, TraceKind.Message, message.ToStringAndClear(), parentSpanId: TraceSpan.Current, fields: TraceFormat.Redacted(fields));
    }

    public override string ToString() => Name;
}
