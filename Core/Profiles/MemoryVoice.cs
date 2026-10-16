using System.Text.RegularExpressions;

namespace AICore.Profiles;

// The game writes a memory's label from the pawn's own point of view ("harmed me", "my brother Treseapeco lost",
// "I butchered humanlike"); under "He remembers Icamdue:" that reads as her memory. The digest states every label
// in the third person about the subject: a first-person word becomes the subject's pronoun, and a label with no
// such word is kept as the game wrote it but inside quotes, so the model reads it as a label rather than a fact
// about the other person.
public static partial class MemoryVoice
{
    public static string ThirdPerson(string label, PawnGender gender)
    {
        ArgumentNullException.ThrowIfNull(label);
        var rewritten = FirstPersonRegex().Replace(label, m => m.Value switch
        {
            "I" => Pronouns.Subject(gender),
            "me" => Pronouns.Objective(gender),
            "my" => Pronouns.Possessive(gender),
            "myself" => Pronouns.Objective(gender) + "self",
            "mine" => gender == PawnGender.Female ? "hers" : Pronouns.Possessive(gender),
            _ => m.Value,
        });
        return ReferenceEquals(rewritten, label) || string.Equals(rewritten, label, StringComparison.Ordinal) ? "'" + label + "'" : rewritten;
    }

    [GeneratedRegex(@"\b(?:I|me|my|myself|mine)\b", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex FirstPersonRegex();
}

// Which records say something about the person: the notable defs whenever they are non-zero, and any other
// record past a threshold (a count of CountThreshold or more, a time of TimeThresholdTicks or more; a few days under a roof says nothing, five days mining does). Everything
// else ("messes cleaned 42", "time finding food and eating 2 hours") is the game's bookkeeping and is dropped from
// the clean tree, so every stage shrinks.
public static class RecordRule
{
    public const double CountThreshold = 100;
    public const long TimeThresholdTicks = 5 * GameTime.TicksPerDay;

    public static IReadOnlySet<string> Notable { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Kills", "KillsHumanlikes", "KillsAnimals", "KillsMechanoids", "KillsEntities",
        "PawnsDowned", "PawnsDownedHumanlikes", "PawnsDownedAnimals", "PawnsDownedMechanoids", "PawnsDownedEntities",
        "DamageDealt", "DamageTaken", "TimesInMentalState", "TimesTendedTo", "TimesTendedOther", "ThingsConstructed",
        "TimeAsColonistOrColonyAnimal", "TimeAsPrisoner",
    };

    public static bool Keep(string def, bool isTime, double value)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (value == 0) return false;
        if (Notable.Contains(def)) return true;
        return isTime ? value >= TimeThresholdTicks : value >= CountThreshold;
    }
}
