using System.Globalization;
using System.Text;
using System.Text.Json;
using AICore.Ledger;
using AICore.Perception;

namespace AICore.Profiles;

// One name a job had: the placeholder key it stands for and the name as the job's input wrote it.
public sealed record NamedText(string Key, string Name);

// The placeholder keys: the player's faction, a settlement by its world object id, a pawn by its thingIDNumber (the
// short name, and the full name under its own key).
public static class NameKeys
{
    public const string Colony = "colony";

    public static string Pawn(int id) => "pawn:" + id.ToString(CultureInfo.InvariantCulture);

    public static string PawnFull(int id) => "pawn:" + id.ToString(CultureInfo.InvariantCulture) + ":full";

    public static string Settlement(int id) => "settlement:" + id.ToString(CultureInfo.InvariantCulture);

    // The pawn a key names (short or full form), or null for any other key.
    public static int? PawnOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!key.StartsWith("pawn:", StringComparison.Ordinal)) return null;
        var rest = key["pawn:".Length..];
        if (rest.EndsWith(":full", StringComparison.Ordinal)) rest = rest[..^":full".Length];
        return int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    // Both names of a pawn: the short one under Pawn(id), the full one under PawnFull(id) when it says more.
    public static IEnumerable<NamedText> ForPawn(int id, string? shortName, string? fullName)
    {
        if (!string.IsNullOrWhiteSpace(shortName)) yield return new NamedText(Pawn(id), shortName);
        if (!string.IsNullOrWhiteSpace(fullName) && !string.Equals(fullName, shortName, StringComparison.Ordinal))
            yield return new NamedText(PawnFull(id), fullName);
    }
}

// Names in stored model text as placeholders, so a rename shows everywhere without rewriting a row. A placeholder is
// ⟦key|name⟧: the key says what it names (NameKeys) and the name is the text it replaced, the fallback when the key no
// longer resolves (a pawn the game discarded). The brackets are U+27E6 and U+27E7, which no prompt shows the model and
// no reply is expected to hold; every grammar's text class allows them, so a stored row round-trips. Tokenize works on
// whole words (Unicode letters, digits and marks), longest name first, so "Borcoton 'Whale' Marbitasem" is replaced
// before "Whale" and a name inside a longer word is left alone; a possessive ("Black's") keeps its suffix outside
// the placeholder. Scripts written without spaces (Han, kana, Hangul, Thai and their neighbours) have no word
// boundaries, so a name that starts or ends in one matches there on the bare name. Matching is case-sensitive: a name
// that is also a common word ("Hope") is replaced only where it is capitalised as the name. An inflected form the
// model wrote ("Blacka") is not the name and stays as written.
public static class NameTokens
{
    public const char Open = '⟦';
    public const char Close = '⟧';
    public const char Separator = '|';

    // Shorter names would match too much, in any script.
    public const int MinNameLength = 2;

    public static string Token(string key, string name)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(name);
        return $"{Open}{key}{Separator}{name}{Close}";
    }

    public static bool IsKey(string? key) =>
        !string.IsNullOrEmpty(key) && key.IndexOfAny([Open, Close, Separator]) < 0 && !key.Any(char.IsWhiteSpace);

    // A name can stand in a placeholder: long enough, one line, and none of the placeholder's own characters.
    public static bool CanTokenize(string? name) =>
        name is not null && name.Trim().Length >= MinNameLength && name.IndexOfAny([Open, Close, Separator, '\n', '\r']) < 0;

    public static bool Contains(string? text) => text is not null && text.Contains(Open, StringComparison.Ordinal);

    public static string Tokenize(string text, IEnumerable<NamedText> names) => new NameSet(names).Tokenize(text);

    // The text with every placeholder filled in: the key's current name when resolve knows it, else the stored name.
    // A broken placeholder (no separator or no close) is left as it stands.
    public static string Render(string text, Func<string, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(resolve);
        if (!Contains(text)) return text;
        var output = new StringBuilder(text.Length);
        var at = 0;
        foreach (var token in Scan(text))
        {
            _ = output.Append(text, at, token.Start - at);
            var current = resolve(token.Key);
            _ = output.Append(string.IsNullOrEmpty(current) ? token.Name : current);
            at = token.Start + token.Length;
        }
        return output.Append(text, at, text.Length - at).ToString();
    }

    // The text with only the placeholders whose key replace knows filled in with what it gives; the rest kept.
    public static string RenderOnly(string text, Func<string, string?> replace)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(replace);
        if (!Contains(text)) return text;
        var output = new StringBuilder(text.Length);
        var at = 0;
        foreach (var token in Scan(text))
        {
            var found = replace(token.Key);
            if (string.IsNullOrEmpty(found)) continue;
            _ = output.Append(text, at, token.Start - at).Append(found);
            at = token.Start + token.Length;
        }
        return output.Append(text, at, text.Length - at).ToString();
    }

    // The text with the stored names, for a reader that knows no current names.
    public static string RenderStored(string text) => Render(text, static _ => null);

    // Every placeholder in the text, in order.
    public static IReadOnlyList<NamedText> Placeholders(string? text) =>
        text is null || !Contains(text) ? [] : [.. Scan(text).Select(t => new NamedText(t.Key, t.Name))];

    internal readonly record struct Found(int Start, int Length, string Key, string Name);

    internal static IEnumerable<Found> Scan(string text)
    {
        var from = 0;
        while (from < text.Length)
        {
            var open = text.IndexOf(Open, from);
            if (open < 0) yield break;
            var separator = text.IndexOf(Separator, open + 1);
            var close = text.IndexOf(Close, open + 1);
            var reopen = text.IndexOf(Open, open + 1);
            if (separator < 0 || close < 0 || separator > close || (reopen >= 0 && reopen < close) || !IsKey(text[(open + 1)..separator]))
            {
                from = open + 1;
                continue;
            }
            yield return new Found(open, close - open + 1, text[(open + 1)..separator], text[(separator + 1)..close]);
            from = close + 1;
        }
    }

    // Letters, digits and combining marks continue a word; anything else ends it.
    internal static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c)
        is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    // Scripts written without spaces between words: Thai, Lao, Myanmar, Khmer, Hangul jamo, kana, Han and Hangul
    // syllables, the halfwidth forms, and (as surrogate halves) the supplementary Han planes.
    internal static bool IsUnspaced(char c) => c switch
    {
        >= '฀' and <= '໿' => true,
        >= 'က' and <= '႟' => true,
        >= 'ᄀ' and <= 'ᇿ' => true,
        >= 'ក' and <= '៿' => true,
        >= '⺀' and <= '⿟' => true,
        >= '぀' and <= 'ヿ' => true,
        >= '㄰' and <= '㆏' => true,
        >= 'ㇰ' and <= 'ㇿ' => true,
        >= '㐀' and <= '䶿' => true,
        >= '一' and <= '鿿' => true,
        >= '가' and <= '힯' => true,
        >= '豈' and <= '﫿' => true,
        >= 'ｦ' and <= 'ￜ' => true,
        _ => char.IsSurrogate(c),
    };
}

// The names one job had, ready to replace in its reply. Entries that cannot stand in a placeholder are dropped, a
// repeated (key, name) pair is kept once, and the longest name is tried first; between two keys with the same name the
// earlier entry wins, so a caller lists the job's own pawn first.
public sealed class NameSet
{
    private readonly NamedText[] ordered;

    public NameSet(IEnumerable<NamedText> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var seen = new HashSet<(string, string)>();
        var kept = new List<NamedText>();
        foreach (var entry in names)
        {
            if (entry is null || !NameTokens.IsKey(entry.Key) || !NameTokens.CanTokenize(entry.Name)) continue;
            var name = entry with { Name = entry.Name.Trim() };
            if (seen.Add((name.Key, name.Name))) kept.Add(name);
        }
        Entries = kept;
        ordered = [.. kept.Select((n, i) => (n, i)).OrderByDescending(p => p.n.Name.Length).ThenBy(p => p.i).Select(p => p.n)];
    }

    public static NameSet Empty { get; } = new([]);

    public IReadOnlyList<NamedText> Entries { get; }

    public NameSet With(IEnumerable<NamedText> more) => new(Entries.Concat(more));

    // The text with every whole-word occurrence of a name replaced by its placeholder; placeholders already there are
    // kept as they are, so tokenizing twice changes nothing.
    public string Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (ordered.Length == 0 || text.Length == 0) return text;
        var taken = new bool[text.Length];
        foreach (var token in NameTokens.Scan(text))
            Array.Fill(taken, true, token.Start, token.Length);
        var found = new List<(int Start, int Length, string Key)>();
        foreach (var name in ordered)
        {
            var at = 0;
            while ((at = text.IndexOf(name.Name, at, StringComparison.Ordinal)) >= 0)
            {
                var length = name.Name.Length;
                if (Free(taken, at, length) && Bounded(text, at, length))
                {
                    Array.Fill(taken, true, at, length);
                    found.Add((at, length, name.Key));
                    at += length;
                }
                else
                {
                    at++;
                }
            }
        }
        if (found.Count == 0) return text;
        found.Sort((a, b) => a.Start.CompareTo(b.Start));
        var output = new StringBuilder(text.Length + (found.Count * 16));
        var from = 0;
        foreach (var (start, length, key) in found)
        {
            _ = output.Append(text, from, start - from).Append(NameTokens.Token(key, text.Substring(start, length)));
            from = start + length;
        }
        return output.Append(text, from, text.Length - from).ToString();
    }

    private static bool Free(bool[] taken, int start, int length)
    {
        for (var i = start; i < start + length; i++)
        {
            if (taken[i]) return false;
        }
        return true;
    }

    // A whole word: the character on each side is no word character, unless the name's edge or that character is in
    // a script written without spaces.
    private static bool Bounded(string text, int start, int length)
    {
        var first = text[start];
        var last = text[start + length - 1];
        return Edge(start - 1 >= 0 ? text[start - 1] : null, first) && Edge(start + length < text.Length ? text[start + length] : null, last);
    }

    private static bool Edge(char? outside, char inside) =>
        outside is not { } c || !NameTokens.IsWordChar(c) || NameTokens.IsUnspaced(c) || NameTokens.IsUnspaced(inside);
}

// Current names by placeholder key, as the game reported them when the directory was taken; immutable, so any
// thread may read it.
// Labels are the pawns the game holds that have no name of their own (an animal nobody named), each key with the pawn's
// label in the game's language now. They are no names: Resolve, Known and a job's NameSet leave them out, so nothing is
// tokenized as one, but a placeholder made of one before (a "guinea pig" taken for a name) renders as the label.
public sealed class NameDirectory(IReadOnlyDictionary<string, string> names, IReadOnlyDictionary<string, string>? labels = null)
{
    private readonly IReadOnlyDictionary<string, string> labels = labels ?? new Dictionary<string, string>(StringComparer.Ordinal);

    public static NameDirectory Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

    // Every key the directory renders, with what it renders as now: a name, or a label for a pawn without one.
    public IReadOnlyDictionary<string, string> Current
    {
        get
        {
            var all = new Dictionary<string, string>(labels, StringComparer.Ordinal);
            foreach (var (key, name) in names) all[key] = name;
            return all;
        }
    }

    public string? Resolve(string key) => names.TryGetValue(key, out var name) ? name : null;

    public bool IsLabel(string key) => labels.ContainsKey(key);

    public string Render(string text) => NameTokens.Render(text, key => Resolve(key) ?? (labels.TryGetValue(key, out var label) ? label : null));

    // Only the placeholders of labels rendered, every name's placeholder kept: a stored text as a job that must not
    // take a label for a name is sent it.
    public string RenderLabels(string text) => NameTokens.RenderOnly(text, key => labels.TryGetValue(key, out var label) ? label : null);

    // The directory with more labels, for one job that knows labels the game no longer holds (Gone).
    public NameDirectory WithLabels(IReadOnlyDictionary<string, string> more)
    {
        ArgumentNullException.ThrowIfNull(more);
        var merged = new Dictionary<string, string>(labels, StringComparer.Ordinal);
        foreach (var (key, label) in more) _ = merged.TryAdd(key, label);
        return new NameDirectory(names, merged);
    }

    // The pawns whose placeholders the directory knows neither as a name nor as a label: pawns the game discarded.
    public IReadOnlySet<int> Unresolved(IEnumerable<NamedText> placeholders)
    {
        ArgumentNullException.ThrowIfNull(placeholders);
        return placeholders.Where(p => Resolve(p.Key) is null && !IsLabel(p.Key)).Select(p => NameKeys.PawnOf(p.Key)).OfType<int>().ToHashSet();
    }

    // The placeholders of discarded pawns that history recorded as unnamed, each key with the label it stored: no
    // name, so a job treats them as labels (WithLabels), a word of the text's language. A discarded named pawn keeps
    // its placeholder and stored name.
    public IReadOnlyDictionary<string, string> Gone(IEnumerable<NamedText> placeholders, IReadOnlySet<int> unnamed)
    {
        ArgumentNullException.ThrowIfNull(placeholders);
        ArgumentNullException.ThrowIfNull(unnamed);
        var gone = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var placeholder in placeholders)
        {
            if (Resolve(placeholder.Key) is null && !IsLabel(placeholder.Key) && NameKeys.PawnOf(placeholder.Key) is { } id && unnamed.Contains(id))
                _ = gone.TryAdd(placeholder.Key, placeholder.Name);
        }
        return gone;
    }

    // The current names (and labels) of the keys asked for that the directory knows, for a job's names param.
    public IReadOnlyDictionary<string, string> Subset(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var subset = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (names.TryGetValue(key, out var name) || labels.TryGetValue(key, out name)) subset[key] = name;
        }
        return subset;
    }

    // A placeholder's key with its current name and with the name it stored, so a reply that copies either is
    // replaced again; a label's placeholder gives none.
    public IEnumerable<NamedText> Known(IEnumerable<NamedText> placeholders)
    {
        ArgumentNullException.ThrowIfNull(placeholders);
        return Both();

        IEnumerable<NamedText> Both()
        {
            foreach (var placeholder in placeholders)
            {
                if (IsLabel(placeholder.Key)) continue;
                if (Resolve(placeholder.Key) is { } current) yield return placeholder with { Name = current };
                yield return placeholder;
            }
        }
    }
}

// The stored parts' texts as placeholders and back: every free text a part holds goes through one function, the
// one-word persona slots and the bookkeeping fields excepted.
public static class StoredNames
{
    public static PawnOrigin Map(PawnOrigin origin, Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(map);
        return origin with
        {
            Text = map(origin.Text),
            Childhood = origin.Childhood is null ? null : map(origin.Childhood),
            Adulthood = origin.Adulthood is null ? null : map(origin.Adulthood),
        };
    }

    public static Persona Map(Persona persona, Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(persona);
        ArgumentNullException.ThrowIfNull(map);
        return persona with
        {
            Wants = new(persona.Wants.Select(w => w with { Text = map(w.Text) })),
            Fears = new(persona.Fears.Select(f => f with { Text = map(f.Text) })),
            Habit = persona.Habit with { Text = map(persona.Habit.Text) },
            Secret = map(persona.Secret),
        };
    }

    public static PawnSaga Map(PawnSaga saga, Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(saga);
        ArgumentNullException.ThrowIfNull(map);
        return saga with { Entries = [.. saga.Entries.Select(e => Map(e, map))] };
    }

    public static SagaEntry Map(SagaEntry entry, Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(map);
        return entry with { Text = map(entry.Text) };
    }

    public static PawnMemoryState Map(PawnMemoryState memory, Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(map);
        return memory with { Text = map(memory.Text) };
    }

    // The encounter's free texts: the labels and the letter (def names, biome and kinds hold no names).
    public static PawnEncounter Map(PawnEncounter encounter, Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        ArgumentNullException.ThrowIfNull(map);
        return encounter with
        {
            Where = encounter.Where with { Label = Optional(encounter.Where.Label, map), Faction = Optional(encounter.Where.Faction, map) },
            How = encounter.How with
            {
                Label = Optional(encounter.How.Label, map),
                Faction = Optional(encounter.How.Faction, map),
                LetterLabel = Optional(encounter.How.LetterLabel, map),
                Letter = Optional(encounter.How.Letter, map),
            },
            PawnFaction = Optional(encounter.PawnFaction, map),
        };
    }

    private static string? Optional(string? text, Func<string, string> map) => text is null ? null : map(text);

    public static IEnumerable<string?> Texts(PawnEncounter? encounter) => encounter is null
        ? []
        : [encounter.Where.Label, encounter.Where.Faction, encounter.How.Label, encounter.How.Faction, encounter.How.LetterLabel, encounter.How.Letter, encounter.PawnFaction];

    // Every placeholder in the texts given, for the names a job's input carried.
    public static IEnumerable<NamedText> Placeholders(params IEnumerable<string?>[] texts) =>
        texts.SelectMany(t => t).SelectMany(NameTokens.Placeholders);

    public static IEnumerable<string?> Texts(PawnOrigin? origin) => origin is null ? [] : [origin.Text, origin.Childhood, origin.Adulthood];

    public static IEnumerable<string?> Texts(Persona? persona) => persona is null
        ? []
        : [.. persona.Wants.Select(w => w.Text), .. persona.Fears.Select(f => f.Text), persona.Habit.Text, persona.Secret];

    public static IEnumerable<string?> Texts(PawnSaga? saga) => saga is null ? [] : saga.Entries.Select(e => (string?)e.Text);

    // The free texts of a state row of one of the kinds that hold placeholders; none for any other kind.
    public static IEnumerable<string?> Texts(StateRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Kind switch
        {
            PawnOrigin.Kind => Texts(PawnOrigin.FromJson(row.PayloadJson)),
            Persona.Kind => Texts(Persona.FromJson(row.PayloadJson)),
            PawnSaga.Kind => Texts(PawnSaga.FromJson(row.PayloadJson)),
            PawnMemoryState.Kind => PawnMemoryState.FromJson(row.PayloadJson) is { } memory ? [memory.Text] : [],
            _ => [],
        };
    }
}

// The pawns an event's payload names, as the payload recorded them (the name at the time).
public static class PayloadPeople
{
    public static IEnumerable<PawnRef> Of(EventPayload? payload) => payload switch
    {
        EventPayload.Death d => Present(d.Pawn, d.Killer),
        EventPayload.Downed d => Present(d.Pawn, d.Attacker),
        EventPayload.CarriedOff c => Present(c.Pawn, c.Carrier),
        EventPayload.MentalState m => Present(m.Pawn, m.Other),
        EventPayload.Tale t => t.Pawns ?? [],
        EventPayload.Interaction i => Present(i.Initiator, i.Recipient),
        EventPayload.Thought t => Present(t.Pawn, t.Other),
        EventPayload.Conversation c => Present([c.Initiator, .. c.Speakers ?? [], c.About]).Distinct(),
        _ => [],
    };

    public static IEnumerable<PawnRef> Of(StoredEvent stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        return Of(Decode(stored));
    }

    // The placeholders of the model text a payload holds: a conversation's lines and gist (every other field keeps the
    // names as they stood).
    public static IEnumerable<NamedText> Placeholders(EventPayload? payload) =>
        payload is EventPayload.Conversation c
            ? (c.Lines ?? []).SelectMany(line => NameTokens.Placeholders(line.Text)).Concat(c.Gist is null ? [] : NameTokens.Placeholders(c.Gist))
            : [];

    // Every named pawn the events name, as NamedText under the pawn's short key, then the placeholders their model
    // text holds under the names they stored. A pawn recorded as unnamed (an animal under its kind's label) is no
    // name: its label is a word of the text's language.
    public static IEnumerable<NamedText> Names(IEnumerable<StoredEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return events.SelectMany(stored => NamesOf(Decode(stored)));
    }

    private static IEnumerable<NamedText> NamesOf(EventPayload? payload)
    {
        var people = Of(payload).ToList();
        var unnamed = people.Where(person => person.Unnamed == true).Select(person => person.Id).ToHashSet();
        foreach (var person in people.Where(person => person.Unnamed != true)) yield return new NamedText(NameKeys.Pawn(person.Id), person.Name);
        foreach (var placeholder in Placeholders(payload))
        {
            if (NameKeys.PawnOf(placeholder.Key) is not { } id || !unnamed.Contains(id)) yield return placeholder;
        }
    }

    private static EventPayload? Decode(StoredEvent stored)
    {
        try
        {
            return stored.DecodePayload();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<PawnRef> Present(params PawnRef?[] refs) => refs.OfType<PawnRef>();
}

// Marks a timeline whose stored texts have been given placeholders (kind "name_placeholders"): the migration runs once
// per timeline and version, and a descendant timeline sees its ancestor's mark through the chain. Version 2 adds the
// people a conversation names, so the rows version 1 left a speaker's name plain in run again.
public sealed record NameMigrationMark(int Version, long Tick)
{
    public const string Kind = "name_placeholders";
    public const string Key = "timeline";
    public const int CurrentVersion = 2;

    public string ToJson() => JsonSerializer.Serialize(this, ProfileJsonContext.Default.NameMigrationMark);

    public static NameMigrationMark? FromJson(string json) => ProfileJson.Read(json, ProfileJsonContext.Default.NameMigrationMark);
}

// One row the migration rewrites as a new version: what it read (by seq, so a row written meanwhile is left alone)
// and the payload with placeholders.
public sealed record MigratedRow(string Kind, string Key, long ReadSeq, string PayloadJson);

// The one-time pass that gives the rows stored before placeholders existed the same exact-name replacement a reply
// gets as it is stored: origins (paragraph and parts), personas (their phrases), sagas and memories. Pure: the caller
// reads the rows, hands the names each pawn's texts may hold, and appends the versions this returns.
public static class NameMigration
{
    public static IReadOnlyList<string> Kinds { get; } = [PawnOrigin.Kind, Persona.Kind, PawnSaga.Kind, PawnMemoryState.Kind];

    public static IReadOnlyList<MigratedRow> Plan(IEnumerable<StateRow> rows, Func<int, NameSet> namesFor)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(namesFor);
        var migrated = new List<MigratedRow>();
        foreach (var row in rows)
        {
            if (!int.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pawn)) continue;
            if (Migrate(row, namesFor(pawn)) is { } changed) migrated.Add(changed);
        }
        return migrated;
    }

    // The row with placeholders, or null when nothing in it changes (or it does not parse).
    public static MigratedRow? Migrate(StateRow row, NameSet names)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(names);
        string? json = row.Kind switch
        {
            PawnOrigin.Kind => PawnOrigin.FromJson(row.PayloadJson) is { } o && StoredNames.Map(o, names.Tokenize) is var t && t != o ? t.ToJson() : null,
            Persona.Kind => Persona.FromJson(row.PayloadJson) is { } p && StoredNames.Map(p, names.Tokenize) is var tp && tp != p ? tp.ToJson() : null,
            PawnSaga.Kind => PawnSaga.FromJson(row.PayloadJson) is { } s && StoredNames.Map(s, names.Tokenize) is var ts && !ts.Entries.SequenceEqual(s.Entries) ? ts.ToJson() : null,
            PawnMemoryState.Kind => PawnMemoryState.FromJson(row.PayloadJson) is { } m && StoredNames.Map(m, names.Tokenize) is var tm && tm != m ? tm.ToJson() : null,
            _ => null,
        };
        return json is null ? null : new MigratedRow(row.Kind, row.Key, row.Seq, json);
    }
}

// What a job's names are read from in the ledger, off the game thread: the placeholders the rows the server reads for
// a pawn may hold, and the people the events a job covers name.
public static class StoredNameInputs
{
    // Every placeholder in the pawn's stored parts (origin, persona, saga, memory) and in its score reasons: the keys a
    // consolidation's anchors or a saga's moment may show the server.
    public static IReadOnlyList<NamedText> PawnPlaceholders(LedgerSession session, int pawn)
    {
        ArgumentNullException.ThrowIfNull(session);
        var key = ProfileText.Key(pawn);
        var texts = new List<string?>();
        foreach (var kind in NameMigration.Kinds)
        {
            if (session.LatestState(kind, key) is { } row) texts.AddRange(StoredNames.Texts(row));
        }
        texts.AddRange(session.Query.SalienceForPawn(pawn).Select(s => s.Reason));
        return [.. StoredNames.Placeholders(texts)];
    }

    // The people the pawn's events with SinceSeq < seq <= ThroughSeq name, as the events recorded them.
    public static IReadOnlyList<NamedText> WindowPeople(LedgerSession session, int pawn, long sinceSeq, long throughSeq)
    {
        ArgumentNullException.ThrowIfNull(session);
        var seqs = session.Query.PawnEventSeqs(pawn, sinceSeq).Where(s => s <= throughSeq).ToList();
        return seqs.Count == 0 ? [] : [.. PayloadPeople.Names(session.Query.EventsBySeq(seqs)).Distinct()];
    }

    // The people the events of the pawn's top memories name, as a consolidation's anchors show them: the server's
    // ANCHOR_MEMORIES ranked at the job's tick, and for a rebuild window only events through its SinceSeq.
    public static IReadOnlyList<NamedText> AnchorPeople(LedgerSession session, int pawn, long nowTick, long? throughSeq = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var memories = session.Query.TopMemories(pawn, ConsolidationLimits.AnchorMemories, nowTick, DecayPolicy.Default, throughSeq);
        return [.. PayloadPeople.Names(memories.Select(m => m.Event)).Distinct()];
    }

    // Which of the pawns history records as unnamed: a reference to one that carries Unnamed, in its own events or in
    // the subject's (a thought names its other pawn without listing it among the event's pawns).
    public static IReadOnlySet<int> Unnamed(LedgerSession session, int subject, IReadOnlySet<int> pawns)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pawns);
        if (pawns.Count == 0) return new HashSet<int>();
        var events = pawns.SelectMany(p => session.Query.EventsForPawn(p, 0)).Concat(session.Query.EventsBySeq(session.Query.PawnEventSeqs(subject, 0)));
        return events.SelectMany(PayloadPeople.Of).Where(person => person.Unnamed == true && pawns.Contains(person.Id)).Select(person => person.Id).ToHashSet();
    }

    // The people the event and the pawn's events around it name (before and after it, as the saga job reads them).
    public static IReadOnlyList<NamedText> PeopleAround(LedgerSession session, int pawn, long eventSeq, int before, int after)
    {
        ArgumentNullException.ThrowIfNull(session);
        var seqs = session.Query.PawnEventSeqs(pawn, 0);
        var at = seqs.ToList().BinarySearch(eventSeq);
        var near = at < 0 ? [eventSeq] : seqs.Skip(Math.Max(0, at - before)).Take(before + after + 1).Append(eventSeq).ToList();
        return [.. PayloadPeople.Names(session.Query.EventsBySeq(near.Distinct())).Distinct()];
    }
}
