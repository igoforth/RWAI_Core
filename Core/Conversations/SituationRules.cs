using System.Globalization;

namespace AICore.Conversations;

// How a pawn stands when a situation would voice it, as the game side reads it: able to say something aloud (alive, on
// the map, conscious and able to talk; downed counts, since a downed pawn can still speak), knocked out, dead, or
// silent for another reason (asleep, unable to talk, off the map).
public enum SpeakerState
{
    Speaks,
    Unconscious,
    Dead,
    Silent,
}

public enum AftermathShape
{
    None,
    // both fighters talk
    Dyad,
    // the one still conscious stands over the other and speaks alone
    Alone,
}

// What a fight's end is voiced as: Speaker indexes the pair (0 or 1) for Alone; Skip says why nothing is, for the dev
// feed.
public sealed record AftermathPlan(AftermathShape Shape, int Speaker, string? Skip)
{
    public static AftermathPlan None(string reason) => new(AftermathShape.None, 0, reason);
}

// The situations' pure rules (CONVERSATION.md 20.2): who speaks after a fight, and whether lines that arrived still
// play over the pawns.
public static class SituationRules
{
    // A fight between two who can both speak is a talk; most fights end with one down, and a downed fighter still
    // conscious talks too. When one was knocked out or died, the other speaks alone over them. Fighters on different
    // maps, or with no one able to speak, get nothing.
    public static AftermathPlan Aftermath(SpeakerState first, SpeakerState second, bool sameMap)
    {
        if (!sameMap) return AftermathPlan.None("the fighters are on different maps");
        if (first == SpeakerState.Speaks && second == SpeakerState.Speaks) return new(AftermathShape.Dyad, 0, null);
        if (first == SpeakerState.Speaks && Out(second)) return new(AftermathShape.Alone, 0, null);
        if (second == SpeakerState.Speaks && Out(first)) return new(AftermathShape.Alone, 1, null);
        return AftermathPlan.None($"no one can speak over it (first {Word(first)}, second {Word(second)})");
    }

    private static bool Out(SpeakerState state) => state is SpeakerState.Unconscious or SpeakerState.Dead;

    public static string Word(SpeakerState state) => state switch
    {
        SpeakerState.Speaks => "can speak",
        SpeakerState.Unconscious => "unconscious",
        SpeakerState.Dead => "dead",
        _ => "silent",
    };
}

// Whether a reply's lines play over the speakers. Every speaker must be alive and on one map (a pawn carried counts
// where its carrier is), and the moment must still hold (a break line's break goes on). A reply to an interaction
// plays only near each other and inside LateSeconds, after which the chat loop has moved on; a situation voices what
// already happened to the speakers (a fight's end, a break), so its lines play wherever each stands, downed or carried
// off, whenever the reply lands before its timeout. Lines that do not play are still stored and shown in the log.
public static class ConversationPlayback
{
    public const double LateSeconds = 20;

    // Why the lines do not play, for the dev feed, or null when they do.
    public static string? NotPlayed(bool accompanies, double seconds, bool alive, bool sameMap, bool near, bool momentHolds)
    {
        if (!alive) return "a speaker died";
        if (!sameMap) return "the speakers are on different maps";
        if (!momentHolds) return "the moment passed";
        if (accompanies) return null;
        if (!near) return "the speakers moved apart";
        return seconds <= LateSeconds ? null : string.Create(CultureInfo.InvariantCulture, $"the reply came after {seconds:0.0} s");
    }

    public static bool Plays(bool accompanies, double seconds, bool alive, bool sameMap, bool near, bool momentHolds) =>
        NotPlayed(accompanies, seconds, alive, sameMap, near, momentHolds) is null;
}
