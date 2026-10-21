using AICore.Ledger;

namespace AICore.Perception;

// What one consolidation covers: the pawn, the window it sorts (SinceSeq < seq <= ThroughSeq) and the memory it
// starts from.
public sealed record ConsolidationRequest(int Pawn, long SinceSeq, long ThroughSeq, int Count, PawnMemoryState? Previous);

// The numbers that keep a consolidation inside llamafile's 8k context: up to MaxEvents events of about 40 tokens each
// plus a reply of about 30 tokens per event leave room for the anchors (the server's grounding block, cut to a
// character budget) and the instructions. Reasons and memory text are cut again here, whatever the grammar allowed.
public static class ConsolidationLimits
{
    public const int MaxEvents = 40;

    // How many top memories the anchors show (consolidation.py's ANCHOR_MEMORIES).
    public const int AnchorMemories = 8;
    public const int MaxReasonLength = 160;
    public const int MaxMemoryLength = 1200;
}

// The ledger side of a consolidation, off the game thread: planning reads the pawn's memory row and window, applying
// writes one salience row per scored event and the pawn's memory row. Applying trusts nothing in the result: a seq
// outside the window, a repeat, an unknown decay class or a score out of range is skipped.
public static class ConsolidationLedger
{
    public static ConsolidationRequest Plan(LedgerSession session, int pawn)
    {
        ArgumentNullException.ThrowIfNull(session);
        var row = session.LatestState(PawnMemoryState.Kind, PawnMemoryState.Key(pawn));
        var previous = row is null ? null : PawnMemoryState.FromJson(row.PayloadJson);
        var window = session.Query.PawnWindow(pawn, previous?.ConsolidatedThroughSeq ?? 0);
        return new ConsolidationRequest(pawn, window.SinceSeq, window.ThroughSeq, window.Count, previous);
    }

    // The windows of a run that re-sorts the pawn's whole visible history: up to MaxEvents events each, oldest first,
    // from seq 0 through the newest event the pawn has now. Each window starts where the one before it ends, so the
    // server's window holds exactly its events and none is left out by the cap. Previous is filled in as each
    // window is submitted (null for the first, so the earlier run's text is never its fallback).
    public static IReadOnlyList<ConsolidationRequest> PlanRebuild(LedgerSession session, int pawn, int windowSize = ConsolidationLimits.MaxEvents)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSize);
        var seqs = session.Query.PawnEventSeqs(pawn, 0);
        var windows = new List<ConsolidationRequest>();
        var since = 0L;
        for (var start = 0; start < seqs.Count; start += windowSize)
        {
            var count = Math.Min(windowSize, seqs.Count - start);
            var through = seqs[start + count - 1];
            windows.Add(new ConsolidationRequest(pawn, since, through, count, null));
            since = through;
        }
        return windows;
    }

    // The memory a rebuild window starts from: the row the run wrote for the window before (through exactly its
    // SinceSeq), none for the first.
    public static PawnMemoryState? RebuiltSoFar(LedgerSession session, ConsolidationRequest window)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(window);
        if (window.SinceSeq <= 0) return null;
        var row = session.LatestState(PawnMemoryState.Kind, PawnMemoryState.Key(window.Pawn));
        return row is not null && PawnMemoryState.FromJson(row.PayloadJson) is { } state && state.ConsolidatedThroughSeq == window.SinceSeq ? state : null;
    }

    // Returns how many events were scored. Names are the names the job had (the pawn, the colony, its settlements, the
    // pawn's relatives, the people of the window's events and the placeholders of the rows the anchors were read
    // from): the reasons and the memory text are stored with them replaced by placeholders (NameTokens). Language is
    // the job's, which the memory row records; a reply without a memory keeps the previous text and its language.
    public static int Apply(LedgerSession session, ConsolidationRequest request, JobResult.Consolidation result, long tick, Profiles.NameSet? names = null, SupportedLanguage? language = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Pawn != request.Pawn) throw new ArgumentException($"result for pawn {result.Pawn} applied to pawn {request.Pawn}", nameof(result));
        var scored = new HashSet<long>();
        foreach (var scoredEvent in result.Events ?? [])
        {
            if (scoredEvent is null || scoredEvent.Seq <= request.SinceSeq || scoredEvent.Seq > request.ThroughSeq) continue;
            if (scoredEvent.Score is < SalienceRow.MinScore or > SalienceRow.MaxScore || !TryDecay(scoredEvent.Decay, out var decay)) continue;
            if (!scored.Add(scoredEvent.Seq)) continue;
            var reason = Clip(scoredEvent.Reason, ConsolidationLimits.MaxReasonLength);
            _ = session.SetSalience(request.Pawn, scoredEvent.Seq, scoredEvent.Score, decay, reason is null || names is null ? reason : names.Tokenize(reason),
                MemoryOpennessRules.Parse(scoredEvent.Openness));
        }
        var written = Clip(result.Memory, ConsolidationLimits.MaxMemoryLength);
        var text = (written is null || names is null ? written : names.Tokenize(written)) ?? request.Previous?.Text ?? "";
        var state = new PawnMemoryState(text, request.ThroughSeq, tick, scored.Count, written is null ? request.Previous?.Language : language);
        _ = session.SetState(PawnMemoryState.Kind, PawnMemoryState.Key(request.Pawn), state.ToJson());
        return scored.Count;
    }

    // The consolidation tick of every pawn with a memory row, for LullDetector.Seed.
    public static IReadOnlyList<(int Pawn, long Tick)> ConsolidatedTicks(LedgerSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var found = new List<(int, long)>();
        foreach (var row in session.Query.LatestStates(PawnMemoryState.Kind))
        {
            if (int.TryParse(row.Key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var pawn)
                && PawnMemoryState.FromJson(row.PayloadJson) is { } state)
                found.Add((pawn, state.ConsolidatedTick));
        }
        return found;
    }

    public static bool TryDecay(string? name, out MemoryDecay decay) =>
        Enum.TryParse(name, ignoreCase: true, out decay) && Enum.IsDefined(decay) && !int.TryParse(name, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _);

    private static string? Clip(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max].TrimEnd() + "...";
    }
}
