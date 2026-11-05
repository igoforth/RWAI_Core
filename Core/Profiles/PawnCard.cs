using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AICore.Ledger;

namespace AICore.Profiles;

// The pawn card: what every job that voices a pawn puts into that pawn's system prompt, in a fixed order. The
// persona line (how the pawn acts and speaks), the origin paragraph, the saga oldest first and the memory (what it
// talks about), then the situation, which the caller renders at use time and is not stored. Every part is held to
// its cap here as well, so a card stays near BudgetTokens whatever the rows hold: the table's 1,280 tokens for the
// parts at about 3.5 characters per token (the persona's up to seven phrases of 90 characters among them), plus the
// card's own labels. The persona's secret is never on it: only a conversation's topics carry it. The parts arrive as stored, names as
// placeholders (NameTokens): names resolves a key to its current name, and a placeholder it does not know reads as the
// name it stored, so a card never carries a placeholder.
public static class PawnCard
{
    public const double CharsPerToken = 3.5;
    public const int BudgetTokens = 1350;
    public const int SituationTokens = 250;
    public const int MaxMemoryLength = 600;

    public static string Render(string name, Persona? persona, PawnOrigin? origin, PawnSaga? saga, string? memory, string? situation = null, Func<string, string?>? names = null, PawnCardLabels? labels = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var l = labels ?? PawnCardLabels.English;
        var resolve = names ?? (static _ => null);
        string Fill(string text) => NameTokens.Render(text, resolve);
        // each part is held to its cap after the names are filled in, with room for a longer current name
        string Part(string text, int max) => ProfileText.Fit(Fill(text), max);
        string Phrases(IEnumerable<PersonaPhrase> phrases) => string.Join(l.PhraseSeparator, phrases
            .Take(ProfileLimits.MaxPersonaItems)
            .Select(p => Part(p.Text, ProfileLimits.MaxPersonaPhrase))
            .Where(p => p.Length > 0));
        var text = new StringBuilder();
        if (persona is not null)
        {
            var words = new List<string>();
            if (ProfileText.Clip(persona.Temperament, ProfileLimits.MaxPersonaWord) is { Length: > 0 } temperament) words.Add(TextFrame.Format(l.Temperament, temperament));
            if (ProfileText.Clip(persona.Speech, ProfileLimits.MaxPersonaWord) is { Length: > 0 } speech) words.Add(TextFrame.Format(l.Speech, speech));
            if (ProfileText.Clip(persona.Outlook, ProfileLimits.MaxPersonaWord) is { Length: > 0 } outlook) words.Add(TextFrame.Format(l.Outlook, outlook));
            List<string> sentences = [words.Count > 0 ? TextFrame.Format(l.Persona, name, string.Join(l.ListSeparator, words)) : name + l.FullStop];
            if (Phrases(persona.Wants) is { Length: > 0 } wants) sentences.Add(TextFrame.Format(l.Wants, wants));
            if (Phrases(persona.Fears) is { Length: > 0 } fears) sentences.Add(TextFrame.Format(l.Fears, fears));
            if (Phrases([persona.Habit]) is { Length: > 0 } habit) sentences.Add(TextFrame.Format(l.Habit, habit));
            text.Append(TextFrame.Sentences(sentences));
        }
        else
        {
            text.Append(name);
        }
        text.Append('\n');
        if (origin is not null && Part(origin.Text, ProfileLimits.MaxOrigin) is { Length: > 0 } told) text.Append(TextFrame.Format(l.Origin, told)).Append('\n');
        var entries = saga?.Entries.OrderBy(e => e.Tick).TakeLast(SagaLimits.MaxEntries).ToList() ?? [];
        if (entries.Count > 0)
        {
            text.Append(l.Saga).Append('\n');
            foreach (var entry in entries) text.Append("- ").Append(Part(entry.Text, ProfileLimits.MaxSagaEntry)).Append('\n');
        }
        if (memory is not null && Part(memory, MaxMemoryLength) is { Length: > 0 } mind) text.Append(TextFrame.Format(l.Memory, mind)).Append('\n');
        if (!string.IsNullOrWhiteSpace(situation)) text.Append(situation.Trim()).Append('\n');
        return text.ToString();
    }

    // The voice card a conversation shows (CONVERSATION.md 16.2 and 23): how the pawn speaks and who it is, without what
    // it might talk about, which the conversation draws apart (TopicPool). The server heads the card with the pawn's
    // name, gender and age, so the card starts with the persona's three words in one sentence, then the origin paragraph
    // on its own line, as much of it as the pawn would tell this listener (PawnOrigin.Told: closeness is
    // TopicWeights.Closeness toward the one it speaks to); null when the pawn has neither. The origin keeps its cap,
    // about 215 tokens at most, or the smaller maxOrigin a group's card gets (OriginTold).
    public static string? Voice(Persona? persona, PawnOrigin? origin, double closeness, Func<string, string?>? names = null, PawnCardLabels? labels = null,
        int maxOrigin = ProfileLimits.MaxOrigin)
    {
        var l = labels ?? PawnCardLabels.English;
        var resolve = names ?? (static _ => null);
        var words = new List<string>();
        if (persona is not null)
        {
            if (ProfileText.Clip(persona.Temperament, ProfileLimits.MaxPersonaWord) is { Length: > 0 } temperament) words.Add(TextFrame.Format(l.Temperament, temperament));
            if (ProfileText.Clip(persona.Speech, ProfileLimits.MaxPersonaWord) is { Length: > 0 } speech) words.Add(TextFrame.Format(l.Speech, speech));
            if (ProfileText.Clip(persona.Outlook, ProfileLimits.MaxPersonaWord) is { Length: > 0 } outlook) words.Add(TextFrame.Format(l.Outlook, outlook));
        }
        var told = origin is null
            ? ""
            : OriginTold(StoredNames.Map(origin, text => NameTokens.Render(text, resolve)).Told(closeness), Math.Min(maxOrigin, ProfileLimits.MaxOrigin));
        if (words.Count == 0 && told.Length == 0) return null;
        var card = new StringBuilder();
        if (words.Count > 0) card.AppendJoin(l.ListSeparator, words).Append(l.FullStop).Append('\n');
        if (told.Length > 0) card.Append(told).Append('\n');
        return card.ToString();
    }

    // The told sentences joined, within maxChars: while they run over, the last private sentence goes first, then the
    // last close one, then the last open one, and what is left of the first sentence is fitted to the cap.
    public static string OriginTold(IReadOnlyList<OriginSentence> told, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(told);
        var kept = told.ToList();
        while (kept.Count > 1 && TextFrame.Sentences(kept.Select(s => s.Text)).Length > maxChars)
        {
            var drop = kept.FindLastIndex(s => s.Openness == MemoryOpenness.Private);
            if (drop < 0) drop = kept.FindLastIndex(s => s.Openness == MemoryOpenness.Close);
            kept.RemoveAt(drop < 0 ? kept.Count - 1 : drop);
        }
        return ProfileText.Fit(TextFrame.Sentences(kept.Select(s => s.Text)), maxChars);
    }

    public static int Tokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (int)Math.Ceiling(text.Length / CharsPerToken);
    }
}

// The card's own labels, so a card reads in the game's language: AICore fills one from its keyed strings, and the
// defaults are the English ones. Temperament, Speech and Outlook frame the persona's word ({0}); Persona opens the
// card with the name ({0}) and those three joined ({1}); Wants, Fears, Habit, Origin and Memory frame their text, the
// phrases of one slot joined by PhraseSeparator.
public sealed record PawnCardLabels
{
    public static PawnCardLabels English { get; } = new();

    public string Temperament { get; init; } = "{0} temperament";
    public string Speech { get; init; } = "{0} speech";
    public string Outlook { get; init; } = "{0} outlook";
    public string Persona { get; init; } = "{0}: {1}.";
    public string Wants { get; init; } = "Wants: {0}.";
    public string Fears { get; init; } = "Fears: {0}.";
    public string Habit { get; init; } = "Habit: {0}.";
    public string Origin { get; init; } = "Origin: {0}";
    public string Saga { get; init; } = "Saga:";
    public string Memory { get; init; } = "Memory: {0}";
    public string ListSeparator { get; init; } = ", ";
    // between the phrases of one slot ("Wants: a home; a dog of her own.")
    public string PhraseSeparator { get; init; } = "; ";
    public string FullStop { get; init; } = ".";
}

// Composite format strings that come from a translation: Checked trusts one only when it takes exactly the English
// frame's placeholders and formats, Separator turns a translated mark ("," or "，") into what goes between items,
// and Sentences joins sentences with a space, none after a full-width mark (Chinese and Japanese set none).
public static class TextFrame
{
    private static readonly Regex Placeholder = new(@"\{(?<index>\d+)[^}]*\}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(100));

    public static string Format(string frame, params object[] args) => string.Format(CultureInfo.InvariantCulture, frame, args);

    public static string Checked(string english, string? translated)
    {
        ArgumentNullException.ThrowIfNull(english);
        if (string.IsNullOrWhiteSpace(translated)) return english;
        var indices = Indices(english);
        if (!indices.SetEquals(Indices(translated))) return english;
        try
        {
            var count = indices.Count == 0 ? 0 : indices.Max(i => int.Parse(i, CultureInfo.InvariantCulture)) + 1;
            _ = string.Format(CultureInfo.InvariantCulture, translated, Enumerable.Repeat<object>("a", count).ToArray());
            return translated;
        }
        catch (FormatException)
        {
            return english;
        }
    }

    // A translated punctuation mark as a separator: the mark followed by a space, unless it is full width.
    public static string Separator(string english, string? translated)
    {
        ArgumentNullException.ThrowIfNull(english);
        var mark = string.IsNullOrWhiteSpace(translated) ? english.Trim() : translated.Trim();
        return FullWidth(mark[^1]) ? mark : mark + " ";
    }

    public static string Sentences(IEnumerable<string> sentences)
    {
        ArgumentNullException.ThrowIfNull(sentences);
        var text = new StringBuilder();
        foreach (var sentence in sentences.Where(s => s.Length > 0))
        {
            if (text.Length > 0 && !FullWidth(text[^1])) text.Append(' ');
            text.Append(sentence);
        }
        return text.ToString();
    }

    public static bool FullWidth(char c) => c is (>= '\u3000' and <= '\u303f') or (>= '\uff00' and <= '\uffef');

    private static HashSet<string> Indices(string frame) => [.. Placeholder.Matches(frame).Select(m => m.Groups["index"].Value)];
}
