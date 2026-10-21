using System.Globalization;
using AICore.Ledger;
using AICore.Perception;

namespace AICore.Profiles;

// The language a stored text was written in. Every prompt is in the game's language and names none, so a stored text
// in another language never reaches a prompt: it is translated first (PawnTranslation). Rows written before languages
// were recorded hold none, and were written in English in practice, so they count as English.
public static class TextLanguage
{
    public const SupportedLanguage Unrecorded = SupportedLanguage.English;

    public static SupportedLanguage Of(SupportedLanguage? recorded) => recorded ?? Unrecorded;

    public static bool Differs(SupportedLanguage? recorded, SupportedLanguage current) => Of(recorded) != current;
}

// What a stored text is, which sets its shape and cap on both sides of the wire (translation.KINDS on the server).
public enum TranslationKind
{
    Origin,
    Bio,
    PersonaWord,
    PersonaPhrase,
    Saga,
    Memory,
    Reason,
    Fact,
    Impression,
}

public static class TranslationKinds
{
    public static string WireName(TranslationKind kind) => kind switch
    {
        TranslationKind.Origin => "origin",
        TranslationKind.Bio => "bio",
        TranslationKind.PersonaWord => "persona_word",
        TranslationKind.PersonaPhrase => "persona_phrase",
        TranslationKind.Saga => "saga",
        TranslationKind.Memory => "memory",
        TranslationKind.Reason => "reason",
        TranslationKind.Fact => "fact",
        TranslationKind.Impression => "impression",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    // The stored cap a translated text is cut to, the same the part keeps when it is first written.
    public static int Cap(TranslationKind kind) => kind switch
    {
        TranslationKind.Origin => ProfileLimits.MaxOrigin,
        TranslationKind.Bio => ProfileLimits.MaxOriginPart,
        TranslationKind.PersonaWord => ProfileLimits.MaxPersonaWord,
        TranslationKind.PersonaPhrase => ProfileLimits.MaxPersonaPhrase,
        TranslationKind.Saga => ProfileLimits.MaxSagaEntry,
        TranslationKind.Memory => ConsolidationLimits.MaxMemoryLength,
        TranslationKind.Reason => ConsolidationLimits.MaxReasonLength,
        TranslationKind.Fact => Conversations.AcquaintanceLimits.FactChars,
        TranslationKind.Impression => Conversations.AcquaintanceLimits.ImpressionChars,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

// One stored text sent for translation: its key in the reply, the text as stored (with its name placeholders), its
// kind and the language it was written in (null when the row recorded none).
public sealed record TranslationText(string Key, string Text, TranslationKind Kind, SupportedLanguage? Source);

// A pawn's stored parts that prompts read: the origin (and its Bio parts), the persona, the saga and the memory row.
public sealed record PawnRecords(PawnOrigin? Origin, Persona? Persona, PawnSaga? Saga, PawnMemoryState? Memory)
{
    // Whether every text holds the current language; checked before each job that embeds them, without allocating.
    public bool InLanguage(SupportedLanguage current) => Mismatched(current) == 0;

    // How many rows hold a text in another language: the origin (its paragraph or its parts), the persona, the saga
    // (any entry) and the memory row each count once.
    public int Mismatched(SupportedLanguage current)
    {
        var rows = 0;
        if (Origin is { } origin && (OriginDiffers(origin, current) || PartsDiffer(origin, current))) rows++;
        if (Persona is { } persona && PersonaDiffers(persona, current)) rows++;
        if (Saga is { } saga && saga.Entries.Any(e => EntryDiffers(e, current))) rows++;
        if (Memory is { } memory && MemoryDiffers(memory, current)) rows++;
        return rows;
    }

    // Only the parts in the current language, for a prompt that cannot wait for a translation (a conversation's card):
    // a part in another language is left out rather than shown.
    public PawnRecords ForPrompt(SupportedLanguage current) => new(
        Origin is { } origin && !OriginDiffers(origin, current) ? origin : null,
        Persona is { } persona && !PersonaDiffers(persona, current) ? persona : null,
        Saga is { } saga ? saga with { Entries = [.. saga.Entries.Where(e => !EntryDiffers(e, current))] } : null,
        Memory is { } memory && !MemoryDiffers(memory, current) ? memory : null);

    public static bool OriginDiffers(PawnOrigin origin, SupportedLanguage current) =>
        !string.IsNullOrWhiteSpace(origin.Text) && TextLanguage.Differs(origin.Language, current);

    public static bool PartsDiffer(PawnOrigin origin, SupportedLanguage current) =>
        origin.HasParts && TextLanguage.Differs(origin.PartsLanguage, current);

    public static bool PersonaDiffers(Persona persona, SupportedLanguage current) =>
        PersonaTexts(persona).Any(slot => slot.Text.Length > 0) && TextLanguage.Differs(persona.Language, current);

    public static bool EntryDiffers(SagaEntry entry, SupportedLanguage current) =>
        !string.IsNullOrWhiteSpace(entry.Text) && TextLanguage.Differs(entry.Language, current);

    public static bool MemoryDiffers(PawnMemoryState memory, SupportedLanguage current) =>
        !string.IsNullOrWhiteSpace(memory.Text) && TextLanguage.Differs(memory.Language, current);

    // The persona's texts under their reply keys: the three words, each want and fear ("wants.0", "fears.1"), the habit
    // and the secret.
    public static IEnumerable<(string Key, string Text, TranslationKind Kind)> PersonaTexts(Persona persona) =>
    [
        ("temperament", persona.Temperament, TranslationKind.PersonaWord),
        ("speech", persona.Speech, TranslationKind.PersonaWord),
        ("outlook", persona.Outlook, TranslationKind.PersonaWord),
        .. persona.Wants.Select((w, i) => (PawnTranslation.PhraseKey("wants", i), w.Text, TranslationKind.PersonaPhrase)),
        .. persona.Fears.Select((f, i) => (PawnTranslation.PhraseKey("fears", i), f.Text, TranslationKind.PersonaPhrase)),
        ("habit", persona.Habit.Text, TranslationKind.PersonaPhrase),
        ("secret", persona.Secret, TranslationKind.PersonaPhrase),
    ];
}

// A score reason a translation of the memory row carried along: the event it scores, the reason as it was sent and
// the translation as stored. The caller writes it as a new score row of the same score and class, and only while the
// pawn's latest row for the event still holds the sent reason.
public sealed record TranslatedReason(long EventSeq, string Sent, string Text);

// What a translation changes: the new versions of the parts (null for a part it leaves as it is) and the reasons to
// write again, each only where the stored text is still the one that was sent.
public sealed record TranslatedRecords(PawnOrigin? Origin, Persona? Persona, PawnSaga? Saga, PawnMemoryState? Memory, IReadOnlyList<TranslatedReason> Reasons)
{
    public bool IsEmpty => Origin is null && Persona is null && Saga is null && Memory is null && Reasons.Count == 0;
}

// How one pawn's stored texts are carried into the current language: which texts go (those in another language, plus
// the score reasons the prompts read when the memory row goes), in batches of whole parts that keep one request
// inside the local model's context, and how an answer becomes new row versions. Source and Tick stay as they were:
// a translation is the same text in another language, and the ledger keeps the earlier version as history.
public static class PawnTranslation
{
    // The score reasons a consolidation's anchors show, which go with the memory.
    public const int Reasons = ConsolidationLimits.AnchorMemories;

    // The most source characters one request carries: with the reply at about a token a character, a batch and its
    // prompt stay well inside the local model's 8k context. A part larger than this goes alone.
    public const int BatchChars = 2400;

    public const string OriginKey = "origin";
    public const string ChildhoodKey = "childhood";
    public const string AdulthoodKey = "adulthood";
    public const string MemoryKey = "memory";

    public static string SagaKey(int index) => "saga." + index.ToString(CultureInfo.InvariantCulture);

    public static string PhraseKey(string slot, int index) => slot + "." + index.ToString(CultureInfo.InvariantCulture);

    public static string ReasonKey(long eventSeq) => "reason." + eventSeq.ToString(CultureInfo.InvariantCulture);

    // The texts to translate, grouped by part so a part's texts travel in one request, and the groups packed into
    // batches of at most batchChars source characters. Reasons are the pawn's top scored reasons (as the anchors
    // read them); they go only with a memory row in another language. Empty when everything is in the language.
    public static IReadOnlyList<IReadOnlyList<TranslationText>> Plan(PawnRecords records, IEnumerable<SalienceRow> reasons, SupportedLanguage current, int batchChars = BatchChars)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(reasons);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchChars);
        var groups = new List<List<TranslationText>>();
        if (records.Origin is { } origin)
        {
            if (PawnRecords.OriginDiffers(origin, current)) groups.Add([new(OriginKey, origin.Text, TranslationKind.Origin, origin.Language)]);
            if (PawnRecords.PartsDiffer(origin, current))
            {
                var parts = new List<TranslationText>();
                if (!string.IsNullOrWhiteSpace(origin.Childhood)) parts.Add(new(ChildhoodKey, origin.Childhood, TranslationKind.Bio, origin.PartsLanguage));
                if (!string.IsNullOrWhiteSpace(origin.Adulthood)) parts.Add(new(AdulthoodKey, origin.Adulthood, TranslationKind.Bio, origin.PartsLanguage));
                groups.Add(parts);
            }
        }
        if (records.Persona is { } persona && PawnRecords.PersonaDiffers(persona, current))
            groups.Add([.. PawnRecords.PersonaTexts(persona).Where(s => s.Text.Length > 0).Select(s => new TranslationText(s.Key, s.Text, s.Kind, persona.Language))]);
        if (records.Saga is { } saga)
        {
            for (var i = 0; i < saga.Entries.Count; i++)
            {
                var entry = saga.Entries[i];
                if (PawnRecords.EntryDiffers(entry, current)) groups.Add([new(SagaKey(i), entry.Text, TranslationKind.Saga, entry.Language)]);
            }
        }
        if (records.Memory is { } memory && PawnRecords.MemoryDiffers(memory, current))
        {
            var group = new List<TranslationText> { new(MemoryKey, memory.Text, TranslationKind.Memory, memory.Language) };
            foreach (var reason in reasons.Where(r => !string.IsNullOrWhiteSpace(r.Reason)).DistinctBy(r => r.EventSeq).Take(Reasons))
                group.Add(new(ReasonKey(reason.EventSeq), reason.Reason!, TranslationKind.Reason, memory.Language));
            groups.Add(group);
        }
        return Pack(groups, batchChars);
    }

    // Groups packed into batches of at most batchChars source characters, a group never split.
    public static IReadOnlyList<IReadOnlyList<TranslationText>> Pack(IEnumerable<IReadOnlyList<TranslationText>> groups, int batchChars = BatchChars)
    {
        var batches = new List<IReadOnlyList<TranslationText>>();
        var batch = new List<TranslationText>();
        var size = 0;
        foreach (var group in groups.Where(g => g.Count > 0))
        {
            var length = group.Sum(t => t.Text.Length);
            if (batch.Count > 0 && size + length > batchChars)
            {
                batches.Add(batch);
                batch = [];
                size = 0;
            }
            batch.AddRange(group);
            size += length;
        }
        if (batch.Count > 0) batches.Add(batch);
        return batches;
    }

    // The new versions an answer makes, against the records as stored now: each translated text is cut to its kind's
    // cap and then stored (store gives it back its name placeholders); a text whose stored version changed since it
    // was sent, or that the answer left empty, keeps its row as it is. The persona changes only when every slot sent
    // came back. Reasons are offered as sent and checked against the stored row by the caller.
    public static TranslatedRecords Apply(PawnRecords stored, IReadOnlyList<TranslationText> sent, IReadOnlyDictionary<string, string> answer, SupportedLanguage language, Func<string, string> store)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(store);
        var bySent = sent.ToDictionary(t => t.Key, StringComparer.Ordinal);
        string? Translated(string key, string current)
        {
            if (!bySent.TryGetValue(key, out var text) || !string.Equals(text.Text, current, StringComparison.Ordinal)) return null;
            if (!answer.TryGetValue(key, out var reply)) return null;
            var clipped = ProfileText.Clip(reply, TranslationKinds.Cap(text.Kind));
            return clipped.Length == 0 ? null : store(clipped);
        }

        PawnOrigin? origin = null;
        if (stored.Origin is { } o)
        {
            var updated = o;
            if (Translated(OriginKey, o.Text) is { } text)
            {
                updated = updated with { Text = text, Language = language };
                // the judged words follow the sentences; a translation that merged or split them is judged again by the split
                if (o.Openness is { Count: > 0 } judged && Conversations.TopicText.Sentences(text).Count != judged.Count) updated = updated with { PartsStale = true };
            }
            var partsSent = bySent.ContainsKey(ChildhoodKey) || bySent.ContainsKey(AdulthoodKey);
            if (partsSent)
            {
                var childhood = o.Childhood is null ? null : Translated(ChildhoodKey, o.Childhood);
                var adulthood = o.Adulthood is null ? null : Translated(AdulthoodKey, o.Adulthood);
                if ((o.Childhood is null || childhood is not null) && (o.Adulthood is null || adulthood is not null))
                    updated = updated with { Childhood = childhood ?? o.Childhood, Adulthood = adulthood ?? o.Adulthood, PartsLanguage = language };
            }
            if (updated != o) origin = updated;
        }

        Persona? persona = null;
        if (stored.Persona is { } p)
        {
            var slots = PawnRecords.PersonaTexts(p).Where(s => bySent.ContainsKey(s.Key)).ToList();
            var values = slots.ToDictionary(s => s.Key, s => s.Kind == TranslationKind.PersonaWord ? Word(Translated(s.Key, s.Text)) : Translated(s.Key, s.Text), StringComparer.Ordinal);
            if (slots.Count > 0 && values.Values.All(v => v is not null))
            {
                string Slot(string key, string kept) => values.TryGetValue(key, out var v) && v is not null ? v : kept;
                // each phrase keeps whom the pawn would tell it: a translation is the same phrase in another language
                EquatableList<PersonaPhrase> Phrases(string slot, EquatableList<PersonaPhrase> kept) =>
                    new(kept.Select((phrase, i) => phrase with { Text = Slot(PhraseKey(slot, i), phrase.Text) }));
                persona = p with
                {
                    Temperament = Slot("temperament", p.Temperament),
                    Speech = Slot("speech", p.Speech),
                    Outlook = Slot("outlook", p.Outlook),
                    Wants = Phrases("wants", p.Wants),
                    Fears = Phrases("fears", p.Fears),
                    Habit = p.Habit with { Text = Slot("habit", p.Habit.Text) },
                    Secret = Slot("secret", p.Secret),
                    Language = language,
                };
            }
        }

        PawnSaga? saga = null;
        if (stored.Saga is { } s)
        {
            var entries = s.Entries.ToList();
            var changed = false;
            for (var i = 0; i < entries.Count; i++)
            {
                if (Translated(SagaKey(i), entries[i].Text) is not { } text) continue;
                entries[i] = entries[i] with { Text = text, Language = language };
                changed = true;
            }
            if (changed) saga = s with { Entries = entries };
        }

        PawnMemoryState? memory = null;
        var reasons = new List<TranslatedReason>();
        if (stored.Memory is { } m && Translated(MemoryKey, m.Text) is { } memoryText)
            memory = m with { Text = memoryText, Language = language };
        foreach (var text in sent.Where(t => t.Kind == TranslationKind.Reason))
        {
            if (!answer.TryGetValue(text.Key, out var reply)) continue;
            var clipped = ProfileText.Clip(reply, TranslationKinds.Cap(TranslationKind.Reason));
            if (clipped.Length > 0 && long.TryParse(text.Key.AsSpan("reason.".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seq))
                reasons.Add(new TranslatedReason(seq, text.Text, store(clipped)));
        }
        return new TranslatedRecords(origin, persona, saga, memory, reasons);
    }

    // A persona word as stored: one word, cut to its cap (a script without spaces keeps its first run).
    private static string? Word(string? text)
    {
        if (text is null) return null;
        var first = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrEmpty(first) ? null : first.Length <= ProfileLimits.MaxPersonaWord ? first : first[..ProfileLimits.MaxPersonaWord];
    }
}
