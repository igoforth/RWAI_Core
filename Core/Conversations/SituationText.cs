using System.Globalization;
using System.Text;
using AICore.Profiles;

namespace AICore.Conversations;

// Where the conversation happens, as plain values read on the game thread: the hour of day (0 to 23), the weather
// and season labels, the room's role label (null outdoors or in a room without a role), the map's name, and notable
// things near the initiator already rendered as sentences.
public sealed record SceneFacts(int Hour, string? Weather, string? Season, string? Room, bool Outdoors, string? Place, IReadOnlyList<string>? Nearby = null);

// The pawn's mood level (0 to 1) beside its own break thresholds.
public sealed record MoodFacts(float Level, float MinorBreak, float MajorBreak, float ExtremeBreak);

// One speaker's view of another pawn in the conversation: the live opinion, the most important relation's label,
// the compatibility, and the strongest opinion memory about the other (its label and the sign of its offset).
public sealed record StanceFacts(string Other, int Opinion, string? Relation, float Compatibility, string? Memory = null, int MemorySign = 0);

// One speaker right now: what it is doing (the job report, or drafted, or its mental state), its mood and the two
// strongest current thoughts, needs past the game's thresholds, health worth mentioning, and its stances.
public sealed record SpeakerFacts(
    string Name,
    string? Activity,
    bool Drafted,
    string? MentalState,
    MoodFacts? Mood,
    IReadOnlyList<string> Thoughts,
    bool Hungry,
    bool Tired,
    bool InPain,
    IReadOnlyList<string> Health,
    IReadOnlyList<StanceFacts> Stances);

// The situation block (CONVERSATION.md 4.2): the scene and shared events, said once, and each speaker's situation
// and stances. Each speaker's part is held to PawnCard.SituationTokens and the scene with the shared events to
// SharedTokens, cut at a sentence or line. Pure: the mod reads the game into the facts and renders here.
public static class SituationText
{
    public const int SharedTokens = 150;
    public const int SpeakerChars = (int)(PawnCard.SituationTokens * PawnCard.CharsPerToken);
    public const int SharedChars = (int)(SharedTokens * PawnCard.CharsPerToken);
    public const int MaxThoughts = 2;
    public const int MaxSharedEvents = 4;

    public static string HourWord(int hour) => hour switch
    {
        < 5 => "Night",
        < 8 => "Early morning",
        < 12 => "Morning",
        < 14 => "Midday",
        < 18 => "Afternoon",
        < 22 => "Evening",
        _ => "Night",
    };

    // The opinion buckets: -100 to -60 hates, to -20 dislikes, to -5 cool, under 5 neutral, to 20 warm, to 60 friend,
    // then close.
    public static string OpinionWord(int opinion) => opinion switch
    {
        <= -60 => "hates",
        <= -20 => "dislikes",
        <= -5 => "cool",
        < 5 => "neutral",
        < 20 => "warm",
        < 60 => "friend",
        _ => "close",
    };

    // The mood against the pawn's own break thresholds, in the words a player reads on the needs tab.
    public static string MoodWord(MoodFacts mood)
    {
        ArgumentNullException.ThrowIfNull(mood);
        if (mood.Level < mood.ExtremeBreak) return "close to breaking";
        if (mood.Level < mood.MajorBreak) return "stressed";
        if (mood.Level < mood.MinorBreak) return "on edge";
        if (mood.Level < 0.65f) return "steady";
        return mood.Level < 0.9f ? "content" : "happy";
    }

    public static string Scene(SceneFacts scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var text = new StringBuilder();
        text.Append(HourWord(scene.Hour));
        if (!string.IsNullOrWhiteSpace(scene.Season)) text.Append(" in ").Append(scene.Season.Trim());
        if (!string.IsNullOrWhiteSpace(scene.Weather)) text.Append(", ").Append(Lower(scene.Weather.Trim()));
        text.Append('.');
        var place = string.IsNullOrWhiteSpace(scene.Place) ? null : scene.Place.Trim();
        if (scene.Outdoors) text.Append(place is null ? " Outdoors." : $" Outdoors at {place}.");
        else if (!string.IsNullOrWhiteSpace(scene.Room)) text.Append(' ').Append(Capital($"the {scene.Room.Trim()}")).Append(place is null ? "." : $" of {place}.");
        else if (place is not null) text.Append(" Indoors at ").Append(place).Append('.');
        foreach (var thing in scene.Nearby ?? []) text.Append(' ').Append(Sentence(thing));
        return text.ToString();
    }

    // The shared recent events, one line each, held to what SharedChars leaves after the scene.
    public static string Events(IEnumerable<string>? sharedEvents, int sceneLength = 0)
    {
        var lines = (sharedEvents ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Take(MaxSharedEvents).Select(e => "- " + Sentence(e)).ToList();
        if (lines.Count == 0) return "";
        var budget = Math.Max(SharedChars / 3, SharedChars - sceneLength);
        return Fit(string.Join('\n', lines), budget);
    }

    public static string Speaker(SpeakerFacts speaker)
    {
        ArgumentNullException.ThrowIfNull(speaker);
        var name = speaker.Name;
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(speaker.MentalState)) text.Append(name).Append(" is in a ").Append(speaker.MentalState.Trim()).Append(". ");
        else if (speaker.Drafted) text.Append(name).Append(" is drafted. ");
        else if (!string.IsNullOrWhiteSpace(speaker.Activity)) text.Append(name).Append(" is ").Append(Activity(speaker.Activity)).Append(' ');
        if (speaker.Mood is { } mood)
        {
            text.Append(name).Append(" is ").Append(MoodWord(mood));
            var thoughts = speaker.Thoughts.Where(t => !string.IsNullOrWhiteSpace(t)).Take(MaxThoughts).ToList();
            if (thoughts.Count > 0) text.Append(": ").AppendJoin(", ", thoughts);
            text.Append(". ");
        }
        List<string> needs = [];
        if (speaker.Hungry) needs.Add("Hungry");
        if (speaker.Tired) needs.Add(needs.Count == 0 ? "Tired" : "tired");
        if (speaker.InPain) needs.Add(needs.Count == 0 ? "In pain" : "in pain");
        if (needs.Count > 0) text.AppendJoin(", ", needs).Append(". ");
        foreach (var line in speaker.Health.Where(h => !string.IsNullOrWhiteSpace(h))) text.Append(Sentence(line)).Append(' ');
        var body = text.ToString().Trim();
        var stances = speaker.Stances.Select(s => Stance(name, s));
        return Fit(string.Join('\n', stances.Prepend(body).Where(l => l.Length > 0)), SpeakerChars);
    }

    // "Ada about Bo: friend (opinion 34), lover; gets on easily; fond memory: kind words."
    public static string Stance(string name, StanceFacts stance)
    {
        ArgumentNullException.ThrowIfNull(stance);
        var text = new StringBuilder();
        text.Append(name).Append(" about ").Append(stance.Other).Append(": ").Append(OpinionWord(stance.Opinion))
            .Append(" (opinion ").Append(stance.Opinion.ToString(CultureInfo.InvariantCulture)).Append(')');
        if (!string.IsNullOrWhiteSpace(stance.Relation)) text.Append(", ").Append(stance.Relation.Trim());
        if (stance.Compatibility > 1f) text.Append("; gets on easily");
        else if (stance.Compatibility < -1f) text.Append("; grates on ").Append(name);
        if (!string.IsNullOrWhiteSpace(stance.Memory) && stance.MemorySign != 0)
            text.Append(stance.MemorySign > 0 ? "; fond memory: " : "; sore memory: ").Append(stance.Memory.Trim());
        return text.Append('.').ToString();
    }

    private static string Activity(string report)
    {
        var line = report.Trim().TrimEnd('.');
        return line.Length == 0 ? "" : char.ToLowerInvariant(line[0]) + line[1..] + ".";
    }

    private static string Sentence(string text)
    {
        var line = text.Trim();
        return line.Length == 0 || line[^1] is '.' or '!' or '?' ? line : line + ".";
    }

    // The game's labels are lowercase already; a label written capitalised reads as a sentence start mid-line.
    private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // Held to max at a line or sentence end where one falls in the second half, else at a word.
    private static string Fit(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text[..max];
        var end = cut.LastIndexOfAny(['\n', '.', '!', '?']);
        if (end >= max / 2) return cut[..(end + (cut[end] == '\n' ? 0 : 1))].TrimEnd();
        return ProfileText.Clip(cut, max);
    }
}
