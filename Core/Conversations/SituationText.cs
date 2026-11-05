using System.Buffers;
using System.Globalization;
using System.Text;
using AICore.Profiles;

namespace AICore.Conversations;

// Where the conversation happens, as plain values read on the game thread: the hour of day (0 to 23), the weather
// and season labels, the room's role label (null outdoors or in a room without a role), the map's name, and notable
// things near the initiator already rendered as sentences. Labels are the game's own, in the game's language.
public sealed record SceneFacts(int Hour, string? Weather, string? Season, string? Room, bool Outdoors, string? Place, IReadOnlyList<string>? Nearby = null);

// The pawn's mood level (0 to 1) beside its own break thresholds.
public sealed record MoodFacts(float Level, float MinorBreak, float MajorBreak, float ExtremeBreak);

// One speaker's view of another pawn in the conversation: the live opinion, the most important relation's label,
// the compatibility, and the strongest opinion memory about the other (its label and the sign of its offset).
public sealed record StanceFacts(string Other, int Opinion, string? Relation, float Compatibility, string? Memory = null, int MemorySign = 0);

// One speaker right now: what it is doing (the job report, or drafted, or its mental state), its mood and the two
// strongest current thoughts, the game's labels of its needs past their thresholds (hunger, rest, pain), the
// conditions worth mentioning (each already "label (part)"), and its stances.
public sealed record SpeakerFacts(
    string Name,
    string? Activity,
    bool Drafted,
    string? MentalState,
    MoodFacts? Mood,
    IReadOnlyList<string> Thoughts,
    IReadOnlyList<string> Needs,
    IReadOnlyList<string> Health,
    IReadOnlyList<StanceFacts> Stances);

// The words and sentence frames the situation block is written in, so the block reads in the game's language: the
// mod fills one from its keyed strings, and the defaults are the English ones. A frame is a composite format string
// whose {n} are named beside it (TextFrame.Checked keeps a translation only when it takes exactly the English
// frame's placeholders). LowerLabels lowers the first letter of a label set inside a sentence (English labels are lowercase
// already, and a job report opens capitalised); a language that capitalises nouns keeps the game's casing.
public sealed record SituationPhrases
{
    public static SituationPhrases English { get; } = new();

    public bool LowerLabels { get; init; } = true;

    // the hour words: before 5, before 8, before 12, before 14, before 18, before 22, then night again
    public string Night { get; init; } = "Night";
    public string EarlyMorning { get; init; } = "Early morning";
    public string Morning { get; init; } = "Morning";
    public string Midday { get; init; } = "Midday";
    public string Afternoon { get; init; } = "Afternoon";
    public string Evening { get; init; } = "Evening";

    // {0} the hour word, {1} the season, {2} the weather
    public string When { get; init; } = "{0}.";
    public string WhenSeason { get; init; } = "{0} in {1}.";
    public string WhenWeather { get; init; } = "{0}, {1}.";
    public string WhenSeasonWeather { get; init; } = "{0} in {1}, {2}.";

    // {0} the place's name; Room's {0} the room's role, RoomOf's {1} the place
    public string Outdoors { get; init; } = "Outdoors.";
    public string OutdoorsAt { get; init; } = "Outdoors at {0}.";
    public string Room { get; init; } = "The {0}.";
    public string RoomOf { get; init; } = "The {0} of {1}.";
    public string IndoorsAt { get; init; } = "Indoors at {0}.";

    // {0} the speaker's name, {1} the mental state, the job report, the mood word or the conditions; MoodThoughts' {2}
    // the thoughts
    public string MentalState { get; init; } = "{0} is in a {1}.";
    public string Drafted { get; init; } = "{0} is drafted.";
    public string Doing { get; init; } = "{0} is {1}.";
    public string Mood { get; init; } = "{0} is {1}.";
    public string MoodThoughts { get; init; } = "{0} is {1}: {2}.";
    public string Conditions { get; init; } = "{0} has {1}.";

    // the mood against the pawn's own break thresholds, in the words a player reads on the needs tab
    public string MoodBreaking { get; init; } = "close to breaking";
    public string MoodStressed { get; init; } = "stressed";
    public string MoodOnEdge { get; init; } = "on edge";
    public string MoodSteady { get; init; } = "steady";
    public string MoodContent { get; init; } = "content";
    public string MoodHappy { get; init; } = "happy";

    // the opinion buckets
    public string OpinionHates { get; init; } = "hates";
    public string OpinionDislikes { get; init; } = "dislikes";
    public string OpinionCool { get; init; } = "cool";
    public string OpinionNeutral { get; init; } = "neutral";
    public string OpinionWarm { get; init; } = "warm";
    public string OpinionFriend { get; init; } = "friend";
    public string OpinionClose { get; init; } = "close";

    // Stance: {0} the speaker, {1} the other, {2} the opinion word, {3} the opinion; Grates' {0} the speaker;
    // FondMemory's and SoreMemory's {0} the memory's label
    public string Stance { get; init; } = "{0} about {1}: {2} ({3})";
    public string GetsOn { get; init; } = "gets on easily";
    public string Grates { get; init; } = "grates on {0}";
    public string FondMemory { get; init; } = "fond memory: {0}";
    public string SoreMemory { get; init; } = "sore memory: {0}";

    // between items of a list, between the clauses of a stance, and after a sentence that brings none of its own
    public string ListSeparator { get; init; } = ", ";
    public string ClauseSeparator { get; init; } = "; ";
    public string FullStop { get; init; } = ".";
}

// The situation block (CONVERSATION.md 4.2): the scene and shared events, said once, and each speaker's situation
// and stances, in the words of a SituationPhrases (English when none is given). Each speaker's part is held to
// PawnCard.SituationTokens and the scene with the shared events to SharedTokens, cut at a sentence or line; a text's
// size is measured by Measure, which counts a character of a script written without spaces (Han, kana, Hangul) as
// the several Latin characters its token costs, so a budget holds as many tokens in Chinese as in English. Pure:
// the mod reads the game into the facts and renders here.
public static class SituationText
{
    public const int SharedTokens = 150;
    public const int SpeakerChars = (int)(PawnCard.SituationTokens * PawnCard.CharsPerToken);
    public const int SharedChars = (int)(SharedTokens * PawnCard.CharsPerToken);
    public const int MaxThoughts = 2;
    public const int MaxSharedEvents = 4;

    // About 1.4 characters of Han, kana or Hangul to a token in the tokenizers the providers use, against 3.5 of
    // Latin text: each such character weighs 2.5.
    public const double UnspacedWeight = PawnCard.CharsPerToken / 1.4;

    private static readonly SearchValues<char> LineEnds = SearchValues.Create("\n.!?。！？");

    public static string HourWord(int hour, SituationPhrases? phrases = null)
    {
        var p = phrases ?? SituationPhrases.English;
        return hour switch
        {
            < 5 => p.Night,
            < 8 => p.EarlyMorning,
            < 12 => p.Morning,
            < 14 => p.Midday,
            < 18 => p.Afternoon,
            < 22 => p.Evening,
            _ => p.Night,
        };
    }

    // The opinion buckets: -100 to -60 hates, to -20 dislikes, to -5 cool, under 5 neutral, to 20 warm, to 60 friend,
    // then close.
    public static string OpinionWord(int opinion, SituationPhrases? phrases = null)
    {
        var p = phrases ?? SituationPhrases.English;
        return opinion switch
        {
            <= -60 => p.OpinionHates,
            <= -20 => p.OpinionDislikes,
            <= -5 => p.OpinionCool,
            < 5 => p.OpinionNeutral,
            < 20 => p.OpinionWarm,
            < 60 => p.OpinionFriend,
            _ => p.OpinionClose,
        };
    }

    // The mood against the pawn's own break thresholds, in the words a player reads on the needs tab.
    public static string MoodWord(MoodFacts mood, SituationPhrases? phrases = null)
    {
        ArgumentNullException.ThrowIfNull(mood);
        var p = phrases ?? SituationPhrases.English;
        if (mood.Level < mood.ExtremeBreak) return p.MoodBreaking;
        if (mood.Level < mood.MajorBreak) return p.MoodStressed;
        if (mood.Level < mood.MinorBreak) return p.MoodOnEdge;
        if (mood.Level < 0.65f) return p.MoodSteady;
        return mood.Level < 0.9f ? p.MoodContent : p.MoodHappy;
    }

    public static string Scene(SceneFacts scene, SituationPhrases? phrases = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var p = phrases ?? SituationPhrases.English;
        var hour = HourWord(scene.Hour, p);
        var season = Label(scene.Season, p);
        var weather = Label(scene.Weather, p);
        List<string> sentences =
        [
            (season, weather) switch
            {
                (null, null) => Format(p.When, hour),
                ({ } s, null) => Format(p.WhenSeason, hour, s),
                (null, { } w) => Format(p.WhenWeather, hour, w),
                ({ } s, { } w) => Format(p.WhenSeasonWeather, hour, s, w),
            },
        ];
        var place = string.IsNullOrWhiteSpace(scene.Place) ? null : scene.Place.Trim();
        var room = Label(scene.Room, p);
        if (scene.Outdoors) sentences.Add(place is null ? p.Outdoors : Format(p.OutdoorsAt, place));
        else if (room is not null) sentences.Add(Capital(place is null ? Format(p.Room, room) : Format(p.RoomOf, room, place)));
        else if (place is not null) sentences.Add(Format(p.IndoorsAt, place));
        sentences.AddRange((scene.Nearby ?? []).Select(thing => Sentence(thing, p)));
        return TextFrame.Sentences(sentences);
    }

    // The shared recent events, one line each, held to what SharedChars leaves after the scene (its Measure).
    public static string Events(IEnumerable<string>? sharedEvents, int sceneLength = 0, SituationPhrases? phrases = null)
    {
        var p = phrases ?? SituationPhrases.English;
        var lines = (sharedEvents ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Take(MaxSharedEvents).Select(e => "- " + Sentence(e, p)).ToList();
        if (lines.Count == 0) return "";
        var budget = Math.Max(SharedChars / 3, SharedChars - sceneLength);
        return Fit(string.Join('\n', lines), budget);
    }

    public static string Speaker(SpeakerFacts speaker, SituationPhrases? phrases = null)
    {
        ArgumentNullException.ThrowIfNull(speaker);
        var p = phrases ?? SituationPhrases.English;
        var name = speaker.Name;
        List<string> sentences = [];
        if (!string.IsNullOrWhiteSpace(speaker.MentalState)) sentences.Add(Format(p.MentalState, name, Label(speaker.MentalState, p)!));
        else if (speaker.Drafted) sentences.Add(Format(p.Drafted, name));
        else if (Activity(speaker.Activity, p) is { } activity) sentences.Add(Format(p.Doing, name, activity));
        if (speaker.Mood is { } mood)
        {
            var thoughts = speaker.Thoughts.Where(t => !string.IsNullOrWhiteSpace(t)).Take(MaxThoughts).Select(t => t.Trim()).ToList();
            sentences.Add(thoughts.Count > 0
                ? Format(p.MoodThoughts, name, MoodWord(mood, p), string.Join(p.ListSeparator, thoughts))
                : Format(p.Mood, name, MoodWord(mood, p)));
        }
        var needs = speaker.Needs.Where(n => !string.IsNullOrWhiteSpace(n)).Select((n, i) => i == 0 ? Capital(n.Trim()) : Label(n, p)!).ToList();
        if (needs.Count > 0) sentences.Add(string.Join(p.ListSeparator, needs) + p.FullStop);
        var conditions = speaker.Health.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => Label(h, p)!).ToList();
        if (conditions.Count > 0) sentences.Add(Format(p.Conditions, name, string.Join(p.ListSeparator, conditions)));
        var body = TextFrame.Sentences(sentences);
        var stances = speaker.Stances.Select(s => Stance(name, s, p));
        return Fit(string.Join('\n', stances.Prepend(body).Where(l => l.Length > 0)), SpeakerChars);
    }

    // "Ada about Bo: friend (34), lover; gets on easily; fond memory: kind words."
    public static string Stance(string name, StanceFacts stance, SituationPhrases? phrases = null)
    {
        ArgumentNullException.ThrowIfNull(stance);
        var p = phrases ?? SituationPhrases.English;
        var text = new StringBuilder(Format(p.Stance, name, stance.Other, OpinionWord(stance.Opinion, p), stance.Opinion.ToString(CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(stance.Relation)) text.Append(p.ListSeparator).Append(stance.Relation.Trim());
        if (stance.Compatibility > 1f) text.Append(p.ClauseSeparator).Append(p.GetsOn);
        else if (stance.Compatibility < -1f) text.Append(p.ClauseSeparator).Append(Format(p.Grates, name));
        if (!string.IsNullOrWhiteSpace(stance.Memory) && stance.MemorySign != 0)
            text.Append(p.ClauseSeparator).Append(Format(stance.MemorySign > 0 ? p.FondMemory : p.SoreMemory, stance.Memory.Trim()));
        return text.Append(p.FullStop).ToString();
    }

    // The text's size in Latin characters' worth of tokens: a character of an unspaced script counts UnspacedWeight.
    public static int Measure(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (int)Math.Ceiling(text.Sum(Weight));
    }

    // One UTF-16 unit's weight: UnspacedWeight for an unspaced script, 1 for anything else and for each half of a
    // surrogate pair.
    internal static double Weight(char c) => NameTokens.IsUnspaced(c) && !char.IsSurrogate(c) ? UnspacedWeight : 1.0;

    // A measured length as a prompt in the language states it, in that language's own characters: a language set
    // mostly in an unspaced script (Chinese, Japanese, Korean) states the measure divided by that script's weight.
    public static int Stated(int length, SupportedLanguage language) =>
        language is SupportedLanguage.ChineseSimplified or SupportedLanguage.ChineseTraditional or SupportedLanguage.Japanese or SupportedLanguage.Korean
            ? (int)(length / UnspacedWeight)
            : length;

    private static string Format(string frame, params object[] args) => TextFrame.Format(frame, args);

    private static string? Activity(string? report, SituationPhrases p)
    {
        var line = report?.Trim().TrimEnd('.', '。') ?? "";
        return line.Length == 0 ? null : Label(line, p);
    }

    // A label set inside a sentence: trimmed, its first letter lowered where the phrases ask for it.
    private static string? Label(string? text, SituationPhrases p)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = text.Trim();
        return p.LowerLabels ? char.ToLowerInvariant(line[0]) + line[1..] : line;
    }

    private static string Sentence(string text, SituationPhrases p)
    {
        var line = text.Trim();
        return line.Length == 0 || LineEnds.Contains(line[^1]) ? line : line + p.FullStop;
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // Held to max (by Measure) at a line or sentence end where one falls in the second half, else at a word.
    internal static string Fit(string text, int max)
    {
        if (Measure(text) <= max) return text;
        var length = 0;
        var size = 0.0;
        while (length < text.Length)
        {
            var next = size + Weight(text[length]);
            if (next > max) break;
            size = next;
            length++;
        }
        var cut = text[..length];
        var end = cut.LastIndexOfAny(LineEnds);
        if (end >= length / 2) return cut[..(end + (cut[end] == '\n' ? 0 : 1))].TrimEnd();
        return ProfileText.Clip(cut, Math.Max(1, length));
    }
}
