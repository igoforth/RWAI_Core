using System.Collections;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using AICore.Ledger;

namespace AICore.Profiles;

// Whom a pawn would tell a part of its profile (MemoryOpenness), judged by the model when the part is written: each
// origin sentence by the split, each want and fear and the habit by the persona job. A part nobody judged (a row from
// before the judgement, a player's new line) counts by its kind; the secret is always private. Never shown to the
// player.
public static class ProfileOpenness
{
    public const MemoryOpenness OriginSentence = MemoryOpenness.Open;
    public const MemoryOpenness Want = MemoryOpenness.Open;
    public const MemoryOpenness Fear = MemoryOpenness.Close;
    public const MemoryOpenness Habit = MemoryOpenness.Open;
    public const MemoryOpenness Secret = MemoryOpenness.Private;

    // The most origin sentences the split judges (the server's profiles.MAX_SPLIT_SENTENCES).
    public const int MaxJudgedSentences = 30;

    // The closeness (TopicWeights.Closeness) from which a speaker tells a close part: a friend (opinion 20 or more)
    // and anyone closer; other kin (0.6) stays below it.
    public const double CloseFrom = 0.65;

    // The closeness from which a speaker tells a private part: opinion 60 or more, a partner, a parent, child or sibling.
    public const double PrivateFrom = 0.9;

    // Whether a part of this openness is told to a listener this close.
    public static bool Tells(MemoryOpenness openness, double closeness) => openness switch
    {
        MemoryOpenness.Private => closeness >= PrivateFrom,
        MemoryOpenness.Close => closeness >= CloseFrom,
        _ => true,
    };
}

// One sentence of an origin paragraph, its place in the paragraph and whom the pawn would tell it.
public sealed record OriginSentence(int Index, string Text, MemoryOpenness Openness);

// A read-only list compared by its items, so a record holding one keeps value equality.
#pragma warning disable CA1710 // a list, named for the equality it adds
[CollectionBuilder(typeof(EquatableList), nameof(EquatableList.Create))]
public sealed class EquatableList<T>(IEnumerable<T> items) : IReadOnlyList<T>, IEquatable<EquatableList<T>>
#pragma warning restore CA1710
{
    private readonly T[] items = [.. items];

    public int Count => items.Length;

    public T this[int index] => items[index];

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(EquatableList<T>? other) => other is not null && items.SequenceEqual(other.items);

    public override bool Equals(object? obj) => Equals(obj as EquatableList<T>);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in items) hash.Add(item);
        return hash.ToHashCode();
    }
}

public static class EquatableList
{
    public static EquatableList<T> Create<T>(ReadOnlySpan<T> items) => new(items.ToArray());
}

// The origin's per-sentence openness as stored: an array of the wire words ("open", "close", "private"). A word this
// build does not know makes the whole list unreadable, so the row falls back to the per-kind rule.
internal sealed class OpennessListConverter : JsonConverter<EquatableList<MemoryOpenness>>
{
    public override EquatableList<MemoryOpenness>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("openness is an array of words");
        var words = new List<MemoryOpenness>();
        var known = true;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String && MemoryOpennessRules.Parse(reader.GetString()) is { } openness) words.Add(openness);
            else
            {
                known = false;
                reader.Skip();
            }
        }
        return known ? new EquatableList<MemoryOpenness>(words) : null;
    }

    public override void Write(Utf8JsonWriter writer, EquatableList<MemoryOpenness> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStartArray();
        foreach (var openness in value) writer.WriteStringValue(MemoryOpennessRules.Word(openness));
        writer.WriteEndArray();
    }
}

// A persona phrase as stored: {"text": ..., "openness": "close"} (openness omitted when nobody judged it); a row from
// before phrases carried openness holds the text alone as a string.
internal sealed class PersonaPhraseConverter : JsonConverter<PersonaPhrase>
{
    public override PersonaPhrase? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadPhrase(ref reader);

    public override void Write(Utf8JsonWriter writer, PersonaPhrase value, JsonSerializerOptions options) => WritePhrase(writer, value);

    internal static PersonaPhrase ReadPhrase(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.String) return new PersonaPhrase(reader.GetString() ?? "");
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("a persona phrase is a string or an object");
        var text = "";
        MemoryOpenness? openness = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            _ = reader.Read();
            if (string.Equals(name, "text", StringComparison.Ordinal) && reader.TokenType == JsonTokenType.String) text = reader.GetString() ?? "";
            else if (string.Equals(name, "openness", StringComparison.Ordinal) && reader.TokenType == JsonTokenType.String) openness = MemoryOpennessRules.Parse(reader.GetString());
            else reader.Skip();
        }
        return new PersonaPhrase(text, openness);
    }

    internal static void WritePhrase(Utf8JsonWriter writer, PersonaPhrase value)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStartObject();
        writer.WriteString("text", value.Text);
        if (value.Openness is { } openness) writer.WriteString("openness", MemoryOpennessRules.Word(openness));
        writer.WriteEndObject();
    }
}

// The persona's wants or fears as stored: an array of phrases; a row from before several phrases holds one string,
// read as a list of that one phrase (none when it is empty).
internal sealed class PersonaPhrasesConverter : JsonConverter<EquatableList<PersonaPhrase>>
{
    public override EquatableList<PersonaPhrase>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            return string.IsNullOrWhiteSpace(text) ? [] : [new PersonaPhrase(text)];
        }
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("persona phrases are an array or a string");
        var phrases = new List<PersonaPhrase>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) phrases.Add(PersonaPhraseConverter.ReadPhrase(ref reader));
        return new EquatableList<PersonaPhrase>(phrases);
    }

    public override void Write(Utf8JsonWriter writer, EquatableList<PersonaPhrase> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        writer.WriteStartArray();
        foreach (var phrase in value) PersonaPhraseConverter.WritePhrase(writer, phrase);
        writer.WriteEndArray();
    }
}

