using System.Text.Json;
using AICore.Ledger;
using AICore.Perception;

namespace AICore.Profiles;

public static class SagaLimits
{
    // The most entries a saga holds; a full saga takes a new one only by retiring one (PawnCard's budget).
    public const int MaxEntries = 6;

    // The bar an event clears to be sung: scored this high for the pawn and classed Permanent by the consolidation.
    public const int MinScore = 9;
}

// One deed in the saga: the event's tick (which orders the entries), the text, the event it came from (null for an
// entry the player added) and the language the text was written in (TextLanguage; null for an entry written before
// languages were recorded).
public sealed record SagaEntry(long Tick, string Text, long? EventSeq = null, SupportedLanguage? Language = null);

// The pawn's later canon (kind "saga", keyed by the pawn id): at most SagaLimits.MaxEntries entries, oldest first,
// held as one versioned value so the current state stays bounded while the ledger keeps every earlier version.
// Source says who wrote the latest version.
public sealed record PawnSaga(IReadOnlyList<SagaEntry> Entries, ProfileSource Source = ProfileSource.Model, long Tick = 0)
{
    public const string Kind = "saga";

    public static string Key(int pawn) => ProfileText.Key(pawn);

    public static PawnSaga Empty { get; } = new([]);

    public bool Holds(long eventSeq) => Entries.Any(e => e.EventSeq == eventSeq);

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.PawnSaga);

    public static PawnSaga? FromJson(string json) => ProfileJson.Read(json, ProfileJsonContext.Default.PawnSaga);
}

// The rules that keep a saga inside its cap, whatever the model answered.
public static class SagaRules
{
    // The event a consolidation hands to the saga job, or null: among the scores Apply accepted (inside the window, a
    // known class, in range), the highest at or above SagaLimits.MinScore classed Permanent, the newest among equals.
    public static long? Candidate(ConsolidationRequest request, JobResult.Consolidation result)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);
        ScoredEvent? best = null;
        foreach (var scored in result.Events ?? [])
        {
            if (scored is null || scored.Seq <= request.SinceSeq || scored.Seq > request.ThroughSeq) continue;
            if (scored.Score is < SagaLimits.MinScore or > SalienceRow.MaxScore) continue;
            if (!ConsolidationLedger.TryDecay(scored.Decay, out var decay) || decay != MemoryDecay.Permanent) continue;
            if (best is null || scored.Score > best.Score || (scored.Score == best.Score && scored.Seq > best.Seq)) best = scored;
        }
        return best?.Seq;
    }

    // The saga after a saga job's reply, or null when it stays as it is. Sent is the entries the job was given and
    // retire indexes them: while the saga has room the candidate is added and retire ignored; once it is full, -1
    // drops the candidate, an index of a sent entry still in the saga swaps it for the candidate, and anything else
    // (no answer, out of range, an entry the player removed meanwhile) keeps the saga unchanged. The result is in
    // tick order and never longer than max. Store turns the candidate's clipped text into the stored one (its names
    // replaced by placeholders, NameTokens).
    public static PawnSaga? Merge(PawnSaga? current, IReadOnlyList<SagaEntry> sent, SagaEntry candidate, int? retire, long tick, int max = SagaLimits.MaxEntries, Func<string, string>? store = null)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        var text = ProfileText.Clip(candidate.Text, ProfileLimits.MaxSagaEntry);
        if (text.Length == 0) return null;
        var entries = (current ?? PawnSaga.Empty).Entries.ToList();
        if (candidate.EventSeq is { } seq && entries.Exists(e => e.EventSeq == seq)) return null;
        if (entries.Count >= max)
        {
            if (retire is not { } index || index < 0 || index >= sent.Count) return null;
            var gone = entries.IndexOf(sent[index]);
            if (gone < 0) return null;
            entries.RemoveAt(gone);
            while (entries.Count >= max) entries.RemoveAt(0);
        }
        entries.Add(candidate with { Text = store is null ? text : store(text) });
        return new PawnSaga([.. entries.OrderBy(e => e.Tick)], ProfileSource.Model, tick);
    }

    // A player's change to one entry: new text in place in the language it was typed in (a new version with Source =
    // Player), or removal when the text is empty. Index is the entry's place in the current saga; anything out of
    // range leaves it as it is.
    public static PawnSaga? Edit(PawnSaga? current, int index, string text, long tick, SupportedLanguage? language = null)
    {
        var entries = (current ?? PawnSaga.Empty).Entries.ToList();
        if (index < 0 || index >= entries.Count) return null;
        var clipped = ProfileText.Clip(text, ProfileLimits.MaxSagaEntry);
        if (clipped.Length == 0) entries.RemoveAt(index);
        else entries[index] = entries[index] with { Text = clipped, Language = language ?? entries[index].Language };
        return new PawnSaga(entries, ProfileSource.Player, tick);
    }

    // A player's new entry, dated now, in the language it was typed in; refused (null) once the saga is full.
    public static PawnSaga? Add(PawnSaga? current, string text, long tick, int max = SagaLimits.MaxEntries, SupportedLanguage? language = null)
    {
        var entries = (current ?? PawnSaga.Empty).Entries.ToList();
        var clipped = ProfileText.Clip(text, ProfileLimits.MaxSagaEntry);
        if (clipped.Length == 0 || entries.Count >= max) return null;
        entries.Add(new SagaEntry(tick, clipped, Language: language));
        return new PawnSaga([.. entries.OrderBy(e => e.Tick)], ProfileSource.Player, tick);
    }
}
