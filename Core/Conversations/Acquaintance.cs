using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Conversations;

// Pair knowledge (CONVERSATION.md 14, revised by the lab of 25): what one pawn holds of another, written by the
// conversations themselves and read by the next. The record is the lab's SK2 shape: the facts the other told or showed,
// and how the holder sees the other, in the holder's words. Open threads and the pair's topics are not kept: the lab
// found threads the refrain's source again, and the told cut and the past talks' gists already move a pair on.
// Knowledge colours how a talk is voiced; it never decides an outcome.

public static class AcquaintanceLimits
{
    public const int KnownFacts = 6;
    public const int FactChars = 90;
    public const int ImpressionChars = 100;
    public const int MinChars = 3;

    // Two facts this alike are one fact told again (Dice over character pairs of the normalized texts), and so is a new
    // fact whose character pairs are this much inside a known one or the other way round (a paraphrase that says a little
    // less or more, which the lab's gpt-6-luna chain let through at 0.8 alone).
    public const double SameFact = 0.8;
    public const double ContainedFact = 0.75;

    // A fact whose conversation the holder has not scored yet counts as the middle of the salience scale.
    public const int UnscoredSalience = 5;

    // The topic pool's prior for a fact the holder knows of the listener (16.4).
    public const double FactBase = 0.3;
}

// One thing the holder learned of the other: the text with name placeholders, the conversation event it came from, and
// the language it was written in (TextLanguage; null counts as English).
public sealed record KnownFact(string Text, long EventSeq, SupportedLanguage? Language = null);

// One versioned state row per ordered pair (kind "acquaintance", key "<holder>:<other>"): the holder's facts of the
// other, at most AcquaintanceLimits.KnownFacts, oldest first; how the holder sees the other and its language; the tick
// of the conversation that wrote this version. Each conversation appends a new version; the ledger keeps the rest.
public sealed record Acquaintance(IReadOnlyList<KnownFact> Facts, string? Impression = null, SupportedLanguage? ImpressionLanguage = null, long Tick = 0)
{
    public const string Kind = "acquaintance";

    public static Acquaintance Empty { get; } = new([]);

    public static string Key(int holder, int other) => string.Create(CultureInfo.InvariantCulture, $"{holder}:{other}");

    public static bool TryKey(string key, out int holder, out int other)
    {
        ArgumentNullException.ThrowIfNull(key);
        holder = other = 0;
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0
            && int.TryParse(key.AsSpan(0, colon), NumberStyles.Integer, CultureInfo.InvariantCulture, out holder)
            && int.TryParse(key.AsSpan(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out other);
    }

    [JsonIgnore]
    public bool IsEmpty => Facts.Count == 0 && string.IsNullOrWhiteSpace(Impression);

    // Every text held to its cap, empty facts gone, the newest KnownFacts kept.
    public Acquaintance Clipped()
    {
        var facts = Facts.Select(f => f with { Text = ProfileText.Clip(f.Text, AcquaintanceLimits.FactChars) }).Where(f => f.Text.Length > 0).ToList();
        if (facts.Count > AcquaintanceLimits.KnownFacts) facts = facts[^AcquaintanceLimits.KnownFacts..];
        var impression = ProfileText.Clip(Impression, AcquaintanceLimits.ImpressionChars);
        return this with { Facts = facts, Impression = impression.Length == 0 ? null : impression };
    }

    // The row with every text mapped (names tokenized on store, rendered on read).
    public Acquaintance Map(Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return this with { Facts = [.. Facts.Select(f => f with { Text = map(f.Text) })], Impression = Impression is null ? null : map(Impression) };
    }

    public IEnumerable<string> Texts() => Facts.Select(f => f.Text).Append(Impression ?? "").Where(t => t.Length > 0);

    // Only the texts in the current language, for a prompt that cannot wait for a translation; Mismatched says whether
    // anything was left out (the holder is then queued for the translator).
    public Acquaintance InLanguage(SupportedLanguage current) => this with
    {
        Facts = [.. Facts.Where(f => !TextLanguage.Differs(f.Language, current))],
        Impression = Impression is not null && !TextLanguage.Differs(ImpressionLanguage, current) ? Impression : null,
    };

    public bool Mismatched(SupportedLanguage current) =>
        Facts.Any(f => TextLanguage.Differs(f.Language, current)) || (!string.IsNullOrWhiteSpace(Impression) && TextLanguage.Differs(ImpressionLanguage, current));

    public bool Equals(Acquaintance? other) =>
        other is not null && Facts.SequenceEqual(other.Facts) && string.Equals(Impression, other.Impression, StringComparison.Ordinal)
        && ImpressionLanguage == other.ImpressionLanguage && Tick == other.Tick;

    public override int GetHashCode() => HashCode.Combine(Facts.Count, Impression, ImpressionLanguage, Tick);

    public string ToJson() => JsonSerializer.Serialize(this, AcquaintanceJsonContext.Default.Acquaintance);

    public static Acquaintance? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonSerializer.Deserialize(json, AcquaintanceJsonContext.Default.Acquaintance) is { } row ? row with { Facts = row.Facts ?? [] } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

// The request's side of pair knowledge: how one speaker sees another (rendered, in the game's language), and the
// ordered pairs whose knowledge the reply writes (speaker indices).
public sealed record PairImpression(int From, int To, string Text);

public sealed record KnowsAsk(int From, int To);

// What the reply says one speaker learned of another: one fact (or none) and how it sees the other now (or none).
public sealed record KnowsLearned(int From, int To, string? Learned, string? Impression);

public static class AcquaintanceRules
{
    // The ordered pairs whose knowledge a conversation reads and may write (speaker indices): both of a dyad; in a
    // group (CONVERSATION.md 24) only the initiator's with each other speaker, 2(n-1), as the group's sides are: every
    // ordered pair of five would be 20, at KNOWS_TOKENS each more reply than the talk itself, and twenty impressions
    // in the prompt.
    public static IReadOnlyList<KnowsAsk> Pairs(int speakers)
    {
        if (speakers < 2) return [];
        if (speakers == 2) return [new KnowsAsk(0, 1), new KnowsAsk(1, 0)];
        var pairs = new List<KnowsAsk>();
        for (var other = 1; other < speakers; other++)
        {
            pairs.Add(new KnowsAsk(0, other));
            pairs.Add(new KnowsAsk(other, 0));
        }
        return pairs;
    }

    // Which ordered pairs a conversation asks knowledge of (25): the Pairs of its speakers when the setting is on, the
    // provider is hosted (the local 4B wrote nothing usable in the lab) and at least two speak.
    public static IReadOnlyList<KnowsAsk> Asks(bool enabled, bool hosted, int speakers) => enabled && hosted ? Pairs(speakers) : [];

    // The row after one conversation's reply, or null when the reply changes nothing. The learned fact (clipped, then
    // stored through `store`, which tokenizes its names) is appended unless it repeats a known one; past the cap the
    // fact from the conversation the holder scored lowest goes first (`scoreOf` gives the holder's score of an event,
    // null when unscored), the oldest among equals. The impression replaces the old one. Texts carry the job's
    // language, the row the conversation's tick.
    public static Acquaintance? Merge(Acquaintance? current, KnowsLearned reply, long eventSeq, long tick, SupportedLanguage language,
        Func<string, string> store, Func<long, int?> scoreOf)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scoreOf);
        var row = current ?? Acquaintance.Empty;
        var facts = row.Facts.ToList();
        var changed = false;
        var learned = ProfileText.Clip(reply.Learned, AcquaintanceLimits.FactChars);
        if (learned.Length >= AcquaintanceLimits.MinChars)
        {
            var stored = store(learned);
            if (!facts.Exists(f => Repeats(f.Text, stored)))
            {
                facts.Add(new KnownFact(stored, eventSeq, language));
                changed = true;
            }
        }
        while (facts.Count > AcquaintanceLimits.KnownFacts)
        {
            var drop = facts
                .Select((f, i) => (Index: i, Score: scoreOf(f.EventSeq) ?? AcquaintanceLimits.UnscoredSalience))
                .OrderBy(f => f.Score).ThenBy(f => f.Index)
                .First().Index;
            facts.RemoveAt(drop);
        }
        var impression = row.Impression;
        var impressionLanguage = row.ImpressionLanguage;
        var seen = ProfileText.Clip(reply.Impression, AcquaintanceLimits.ImpressionChars);
        if (seen.Length >= AcquaintanceLimits.MinChars)
        {
            impression = store(seen);
            impressionLanguage = language;
            changed = true;
        }
        return changed ? new Acquaintance(facts, impression, impressionLanguage, tick) : null;
    }

    // Whether a new fact says again what a known one says.
    public static bool Repeats(string known, string fact) =>
        Similarity(known, fact) >= AcquaintanceLimits.SameFact
        || Math.Max(Containment(fact, known), Containment(known, fact)) >= AcquaintanceLimits.ContainedFact;

    // How much of `part`'s character pairs `whole` holds, 0 to 1, over the same normalized text as Similarity.
    public static double Containment(string part, string whole)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(whole);
        var x = Pairs(Normalized(part));
        if (x.Count == 0) return 0;
        var pool = Pairs(Normalized(whole));
        var common = 0;
        foreach (var pair in x)
        {
            var at = pool.IndexOf(pair);
            if (at < 0) continue;
            common++;
            pool.RemoveAt(at);
        }
        return (double)common / x.Count;
    }

    // How alike two texts are, 0 to 1: Dice's coefficient over the character pairs of their letters and digits,
    // lowercased (a script without spaces compares as well as one with them); name placeholders compare by their key.
    public static double Similarity(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var x = Pairs(Normalized(a));
        var y = Pairs(Normalized(b));
        if (x.Count == 0 || y.Count == 0) return string.Equals(Normalized(a), Normalized(b), StringComparison.Ordinal) ? 1 : 0;
        var common = 0;
        var pool = y.ToList();
        foreach (var pair in x)
        {
            var at = pool.IndexOf(pair);
            if (at < 0) continue;
            common++;
            pool.RemoveAt(at);
        }
        return 2.0 * common / (x.Count + y.Count);
    }

    private static string Normalized(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in NameTokens.Render(text, static key => key))
        {
            if (char.IsLetterOrDigit(c)) plain.Append(char.ToLowerInvariant(c));
        }
        return plain.ToString();
    }

    private static List<string> Pairs(string text)
    {
        var pairs = new List<string>();
        for (var i = 0; i + 1 < text.Length; i++) pairs.Add(text.Substring(i, 2));
        return pairs;
    }
}

// The prompt's side: what one speaker holds of the listener, in the current language and names rendered.
public static class AcquaintanceText
{
    // A fact's key in the told index: the talk it came from and its holder, since one talk teaches each speaker its own fact.
    public static string FactKey(long eventSeq, int holder) => string.Create(CultureInfo.InvariantCulture, $"{eventSeq}@{holder}");

    // The facts as topic items labelled with the listener ("known of Bo"): each a shared thing between the two, keyed by
    // its talk and holder (FactKey) so the told cut follows it, at the fact prior, open (it is already between them).
    public static IReadOnlyList<TopicItem> FactItems(Acquaintance row, int holder, string label)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(label);
        var items = row.Facts
            .Where(f => !string.IsNullOrWhiteSpace(f.Text))
            .Select(f => new TopicItem(TopicKind.Fact, FactKey(f.EventSeq, holder), AcquaintanceLimits.FactBase, MemoryOpenness.Open, true, label.Trim(),
                TopicText.Fit(f.Text.Trim(), TopicPool.MaxItemChars)));
        return [.. items];
    }
}

// What a translation of one holder's rows sends and makes: per row its facts and impression in another language,
// keyed "acq.<other>.fact.<i>" and "acq.<other>.impression", one group per row; the new versions carry the translated
// texts where the stored text is still the one sent, with the job's language and the row's tick unchanged.
public static class AcquaintanceTranslation
{
    public const string Prefix = "acq.";

    public static string FactKey(int other, int index) => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{other}.fact.{index}");

    public static string ImpressionKey(int other) => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{other}.impression");

    public static IReadOnlyList<IReadOnlyList<TranslationText>> Groups(IReadOnlyDictionary<int, Acquaintance> rows, SupportedLanguage current)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var groups = new List<IReadOnlyList<TranslationText>>();
        foreach (var (other, row) in rows.OrderBy(r => r.Key))
        {
            var group = new List<TranslationText>();
            for (var i = 0; i < row.Facts.Count; i++)
            {
                var fact = row.Facts[i];
                if (TextLanguage.Differs(fact.Language, current) && fact.Text.Length > 0) group.Add(new(FactKey(other, i), fact.Text, TranslationKind.Fact, fact.Language));
            }
            if (!string.IsNullOrWhiteSpace(row.Impression) && TextLanguage.Differs(row.ImpressionLanguage, current))
                group.Add(new(ImpressionKey(other), row.Impression, TranslationKind.Impression, row.ImpressionLanguage));
            if (group.Count > 0) groups.Add(group);
        }
        return groups;
    }

    // The rows a translation changes, keyed by the other pawn.
    public static IReadOnlyDictionary<int, Acquaintance> Apply(IReadOnlyDictionary<int, Acquaintance> stored, IReadOnlyList<TranslationText> sent,
        IReadOnlyDictionary<string, string> answer, SupportedLanguage language, Func<string, string> store)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(store);
        var bySent = sent.Where(t => t.Key.StartsWith(Prefix, StringComparison.Ordinal)).ToDictionary(t => t.Key, StringComparer.Ordinal);
        string? Translated(string key, string current)
        {
            if (!bySent.TryGetValue(key, out var text) || !string.Equals(text.Text, current, StringComparison.Ordinal)) return null;
            if (!answer.TryGetValue(key, out var reply)) return null;
            var clipped = ProfileText.Clip(reply, TranslationKinds.Cap(text.Kind));
            return clipped.Length == 0 ? null : store(clipped);
        }
        var changed = new Dictionary<int, Acquaintance>();
        foreach (var (other, row) in stored)
        {
            var facts = row.Facts.ToList();
            var any = false;
            for (var i = 0; i < facts.Count; i++)
            {
                if (Translated(FactKey(other, i), facts[i].Text) is not { } text) continue;
                facts[i] = facts[i] with { Text = text, Language = language };
                any = true;
            }
            var updated = row with { Facts = facts };
            if (row.Impression is { } impression && Translated(ImpressionKey(other), impression) is { } seen)
            {
                updated = updated with { Impression = seen, ImpressionLanguage = language };
                any = true;
            }
            if (any) changed[other] = updated;
        }
        return changed;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Acquaintance))]
public sealed partial class AcquaintanceJsonContext : JsonSerializerContext;
