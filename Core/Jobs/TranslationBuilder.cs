using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AICore.Phrasing;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Jobs;

// translate_texts: one pawn's stored texts written again in the job's language, each under its key, keeping the
// facts, details and names of the source within the cap of the kind that wrote it. Names never reach the model as
// words it could translate: each placeholder shows as a numbered marker, the same number for the same key across the
// job's texts, and the prompt asks for every marker to be copied exactly. A reply that drops a marker, adds one its
// source did not show, or writes the name beside it in brackets is asked for once more through Fault, then refused;
// the markers of the answer are written back as the current names. A text already in the language is not asked for
// and comes back as sent.
public sealed partial class TranslationBuilder : IJobBuilder
{
    public const string RequestName = "translate_texts";

    // The reply at about one token a character, plus the JSON around each text.
    public const int TokensPerText = 16;
    public const int TokensBase = 40;

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var translation = (Job.Translation)job;
        var asked = Asked(translation, context.Language);
        var markers = Markers.Of(asked, translation.Names);
        var tokens = TokensBase + asked.Sum(t => TranslationKinds.Cap(t.Kind) + TokensPerText);
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(asked, markers), Shape(asked), context.Language, Sampling.Factual, tokens, StructuredRequest.DefaultTimeout);
    }

    // The texts the model is asked for: those not already written in the language, or every text when all are.
    public static IReadOnlyList<TranslationText> Asked(Job.Translation job, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(job);
        var pending = job.Texts.Where(t => t.Source != language).ToList();
        return pending.Count > 0 ? pending : job.Texts;
    }

    public static string Prompt(IReadOnlyList<TranslationText> asked, Markers markers)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(markers);
        var listing = string.Join('\n', asked.Select(t => $"[{t.Key}] {markers.Mark(t.Text.Trim())}"));
        var prompt = Prompts.Text(Prompts.Translations.Translate, listing);
        if (markers.Count > 0) prompt += "\n" + Prompts.Text(Prompts.Translations.TranslateNames, string.Join(", ", markers.Numbers.Select(Marker)));
        return prompt;
    }

    // One JSON object holding every key in order, each value bounded by its kind.
    public static ReplyShape Shape(IReadOnlyList<TranslationText> asked)
    {
        ArgumentNullException.ThrowIfNull(asked);
        if (asked.Count == 0) throw new ArgumentException("a translation asks for at least one text", nameof(asked));
        return ReplyShape.Obj([.. asked.Select(t => (t.Key, Shape(t.Kind)))]);
    }

    private static ReplyShape Shape(TranslationKind kind) => kind switch
    {
        TranslationKind.PersonaWord => ReplyShape.Str(1, FixedShapes.MaxWordChars, CharClass.Word, CharClass.WordFirst),
        TranslationKind.PersonaPhrase => ReplyShape.Str(FixedShapes.MinPhraseChars, TranslationKinds.Cap(kind)),
        _ => ReplyShape.Str(1, TranslationKinds.Cap(kind)),
    };

    // The least a text of the kind keeps when cut back to whole sentences; null cuts at the cap.
    private static int? MinKept(TranslationKind kind) => kind switch
    {
        TranslationKind.Origin => OriginBuilder.MinKeptChars,
        TranslationKind.Bio => SplitBuilder.MinKeptChars,
        TranslationKind.Saga => SagaBuilder.MinKeptChars,
        TranslationKind.Memory => WholeSentences.DefaultMinKept,
        _ => null,
    };

    public string? Fault(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var translation = (Job.Translation)job;
        var asked = Asked(translation, context.Language);
        IReadOnlyDictionary<string, string> parsed;
        try
        {
            parsed = ParseReply(reply, asked, translation.Names, context.Language);
        }
        catch (StructuredReplyException)
        {
            // a reply out of shape fails in Parse, with its own reason
            return null;
        }
        var faults = MarkerFaults(parsed, asked, Markers.Of(asked, translation.Names));
        return faults.Count == 0 ? null : string.Join("; ", faults.Select(f => Prompts.Text(f.Key, f.TextKey, f.Marker)));
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var translation = (Job.Translation)job;
        var asked = Asked(translation, context.Language);
        var markers = Markers.Of(asked, translation.Names);
        var answered = ParseReply(reply, asked, translation.Names, context.Language);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in translation.Texts)
            texts[text.Key] = answered.TryGetValue(text.Key, out var value) ? markers.Unmark(value) : text.Text;
        return new JobResult.Translation(translation.Pawn, texts);
    }

    // Each key's text within its kind's cap, markers still in place: a word lowered as the language does, a phrase
    // opened in lowercase unless it opens with a name, a longer text cut back to its whole sentences, and in Chinese
    // and Japanese the punctuation made full width where it stands against the language's own characters.
    public static IReadOnlyDictionary<string, string> ParseReply(string reply, IReadOnlyList<TranslationText> asked, IReadOnlyDictionary<string, string>? names, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var data = JobText.Reply(reply, RequestName);
        var nameWords = new HashSet<string>((names ?? new Dictionary<string, string>(StringComparer.Ordinal)).Values.SelectMany(n => n.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparer.Ordinal);
        var parsed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in asked)
        {
            var value = JobText.Value(data, text.Key) ?? throw new StructuredReplyException($"reply to {RequestName} has no text for {text.Key}");
            value = JobText.OneLine(value);
            if (text.Kind == TranslationKind.PersonaWord)
            {
                if (!JobText.IsWord(value)) throw new StructuredReplyException($"reply to {RequestName}: {text.Key} is not a single word");
                parsed[text.Key] = PhraseCase.Lower(value, language);
                continue;
            }
            value = JobText.Cut(Punctuation.FullWidth(value, language), TranslationKinds.Cap(text.Kind));
            if (MinKept(text.Kind) is { } kept) value = WholeSentences.Keep(value, kept);
            if (text.Kind == TranslationKind.PersonaPhrase) value = PhraseCase.Phrase(value, nameWords, language);
            parsed[text.Key] = value;
        }
        return parsed;
    }

    // One way a reply's text mishandled a marker: lost (the source showed it, the reply does not), extra (the reply
    // shows one its source did not) or glossed (the reply sets it in brackets after words of its own, a name written
    // out beside it); Key is the prompt string that tells the model.
    public sealed record MarkerFault(string TextKey, string Marker, PromptKey Key);

    public static IReadOnlyList<MarkerFault> MarkerFaults(IReadOnlyDictionary<string, string> parsed, IReadOnlyList<TranslationText> asked, Markers markers)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(markers);
        var faults = new List<MarkerFault>();
        foreach (var text in asked)
        {
            var reply = parsed.GetValueOrDefault(text.Key, "");
            var shown = markers.Shown(text.Text);
            var written = MarkerPattern().Matches(reply).Select(m => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture)).ToList();
            faults.AddRange(shown.Where(n => !written.Contains(n)).Select(n => new MarkerFault(text.Key, Marker(n), Prompts.Translations.TranslateLost)));
            faults.AddRange(written.Distinct().Where(n => !shown.Contains(n)).Select(n => new MarkerFault(text.Key, Marker(n), Prompts.Translations.TranslateExtra)));
            faults.AddRange(Glossed().Matches(reply).Select(m => new MarkerFault(text.Key, MarkerPattern().Match(m.Value).Value, Prompts.Translations.TranslateGlossed)));
        }
        return faults;
    }

    public static string Marker(int number) => $"{NameTokens.Open}{number.ToString(CultureInfo.InvariantCulture)}{NameTokens.Close}";

    // The job's placeholders as numbered markers: Numbers maps a placeholder key to its marker's number, in the order
    // the texts first show the keys, and Written maps a number to the name its marker is written back as.
    public sealed class Markers
    {
        private readonly Dictionary<string, int> numbers = new(StringComparer.Ordinal);
        private readonly Dictionary<int, string> written = [];

        public int Count => numbers.Count;

        // The marker numbers in order.
        public IEnumerable<int> Numbers => written.Keys.Order();

        public static Markers Of(IReadOnlyList<TranslationText> texts, IReadOnlyDictionary<string, string>? known)
        {
            ArgumentNullException.ThrowIfNull(texts);
            var markers = new Markers();
            foreach (var text in texts)
            {
                foreach (var placeholder in NameTokens.Placeholders(text.Text))
                {
                    if (markers.numbers.ContainsKey(placeholder.Key)) continue;
                    var number = markers.numbers.Count + 1;
                    markers.numbers[placeholder.Key] = number;
                    var current = known is not null && known.TryGetValue(placeholder.Key, out var name) ? name.Trim() : "";
                    markers.written[number] = current.Length > 0 ? current : placeholder.Name;
                }
            }
            return markers;
        }

        // The text with each placeholder as its marker.
        public string Mark(string text) => NameTokens.RenderOnly(text, key => numbers.TryGetValue(key, out var n) ? Marker(n) : null);

        // The marker numbers the text shows the model once marked, in order, each once.
        public IReadOnlyList<int> Shown(string text) =>
            [.. NameTokens.Placeholders(text).Where(p => numbers.ContainsKey(p.Key)).Select(p => numbers[p.Key]).Distinct()];

        // The text with each known marker written back as its name.
        public string Unmark(string text) =>
            MarkerPattern().Replace(text, m => written.TryGetValue(int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture), out var name) ? name : m.Value);
    }

    [GeneratedRegex(@"⟦(?<n>\d{1,3})⟧", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex MarkerPattern();

    // A marker set in brackets right after other words: the name written out (translated) with the marker as its gloss.
    [GeneratedRegex(@"[(（\[【「『]\s*⟦\d{1,3}⟧\s*[)）\]】」』]", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex Glossed();
}
