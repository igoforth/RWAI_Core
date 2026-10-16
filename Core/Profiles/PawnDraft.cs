using System.Text;

namespace AICore.Profiles;

// The digest as plain sentences in a fixed order: identity and backstories (opening
// with how long the pawn has been a colonist, then "before he joined", which keeps a 2B from making the pawn a child
// of the colony), then traits, skills and belief, then people, then condition and gear. The kidnapping or death gets
// its own sentence with its own date, so no other period in the text can be read as the captivity. A persona, when
// one exists, follows as lines, with its habit marked as one the pawn keeps when able. RenderOrigin is the part
// before the colony, which the origin job retells: identity and backstories, the close family (parents, siblings,
// spouse, children, each with where they stand now, so the origin cannot invent caretakers that clash with them),
// then traits, skills and belief.
public static class PawnDraft
{
    public static string RenderOrigin(PawnDigest digest)
    {
        ArgumentNullException.ThrowIfNull(digest);
        var family = Family(digest);
        return Identity(digest, withStatus: false) + "\n\n" + (family is null ? "" : family + "\n\n") + Character(digest) + "\n";
    }

    // One sentence per close relative, as the people block words them; a relative known only by name says so.
    private static string? Family(PawnDigest digest)
    {
        var pawn = digest.Pawn;
        var His = Pronouns.Capitalize(Pronouns.Possessive(pawn.Subject.Gender));
        var sentences = digest.People
            .Where(person => person.Person.Kin is not null)
            .Select(person => (Rank: FamilyRelations.Rank(person.Person.Kin), Text: His + " " + (person.Person.Relation ?? "relative") + ", " + person.Person.Name + ", " + person.Person.Predicate() + "."))
            .Concat(pawn.Relations
                .Where(relation => relation.KnownOnlyByName && relation.Kin is not null)
                .Select(relation => (Rank: FamilyRelations.Rank(relation.Kin), Text: His + " " + relation.Label + ", " + relation.Name + ", is known only by name.")))
            .OrderBy(sentence => sentence.Rank)
            .Select(sentence => sentence.Text)
            .ToList();
        return sentences.Count == 0 ? null : string.Join(' ', sentences);
    }

    public static string Render(PawnDigest digest, Persona? persona = null)
    {
        ArgumentNullException.ThrowIfNull(digest);
        var text = new StringBuilder();
        text.Append(Identity(digest)).Append("\n\n");
        text.Append(Character(digest)).Append("\n\n");
        if (People(digest) is { } people) text.Append(people).Append("\n\n");
        text.Append(Condition(digest));
        if (persona is not null) text.Append("\n\n").Append(PersonaLines(digest, persona));
        return text.ToString().TrimEnd() + "\n";
    }

    private static string Identity(PawnDigest digest, bool withStatus = true)
    {
        var pawn = digest.Pawn;
        var subject = pawn.Subject;
        var he = Pronouns.Subject(subject.Gender);
        var He = Pronouns.Capitalize(he);
        var sentences = new List<string>();
        var years = pawn.Age.Split(' ')[0];
        var who = subject.FullName + ", called " + subject.ShortName + ", is a " + years + "-year-old " + Pronouns.Noun(subject.Gender);
        var colonist = digest.TimeAsColonistTicks is { } ticks && ticks > 0;
        if (colonist) who += " who joined " + subject.Colony + " " + GameTime.Ago(digest.TimeAsColonistTicks!.Value);
        else if (pawn.Faction is { } faction) who += " of " + PeopleText.Describe(faction);
        sentences.Add(who + ".");
        if (withStatus && pawn.StatusLine is { } status) sentences.Add(StatusSentence(digest, status));
        var before = colonist ? "Before " + he + " joined " + subject.Colony + ", as a child " : "As a child ";
        if (pawn.Childhood is { } childhood) sentences.Add(before + he + " was a " + childhood.Title + ": " + childhood.Description);
        if (pawn.Adulthood is { } adulthood) sentences.Add("As an adult " + he + " was a " + adulthood.Title + ": " + adulthood.Description);
        _ = He;
        return string.Join(' ', sentences);
    }

    private static string StatusSentence(PawnDigest digest, string status)
    {
        var subject = digest.Pawn.Subject;
        var He = Pronouns.Capitalize(Pronouns.Subject(subject.Gender));
        var ago = subject.StatusTick is { } tick ? GameTime.Ago(subject.GameTick - tick) : null;
        return subject.Status switch
        {
            SubjectStatus.Kidnapped => He + " was kidnapped by " + (subject.CaptorFaction ?? "an unknown faction") + (ago is null ? "" : " " + ago) + " and is held captive away from the colony.",
            SubjectStatus.Dead => He + (ago is null ? " is dead." : " died " + ago + "."),
            _ => He + " is " + status + ".",
        };
    }

    private static string Character(PawnDigest digest)
    {
        var pawn = digest.Pawn;
        var subject = pawn.Subject;
        var he = Pronouns.Subject(subject.Gender);
        var He = Pronouns.Capitalize(he);
        var His = Pronouns.Capitalize(Pronouns.Possessive(subject.Gender));
        var sentences = new List<string>();
        foreach (var trait in pawn.Traits)
            sentences.Add(He + " has the trait " + trait.Label + (trait.Description.Length == 0 ? "." : ": " + trait.Description));
        var skills = string.Join(", ", pawn.Skills.Select(s => s.Line().Replace(": ", " ", StringComparison.Ordinal)));
        if (skills.Length > 0) sentences.Add(His + " skills: " + skills + ".");
        if (subject.IncapableOf.Count > 0) sentences.Add(He + " is incapable of " + string.Join(", ", subject.IncapableOf) + " work.");
        if (pawn.Belief is { } belief) sentences.Add(He + " follows the " + belief.Line() + " with " + CleanPawn.Percent(belief.CertaintyPercent) + " certainty.");
        return string.Join(' ', sentences);
    }

    private static string? People(PawnDigest digest)
    {
        if (digest.People.Count == 0 && digest.OtherMemories.Count == 0) return null;
        var pawn = digest.Pawn;
        var subject = pawn.Subject;
        var he = Pronouns.Subject(subject.Gender);
        var He = Pronouns.Capitalize(he);
        var His = Pronouns.Capitalize(Pronouns.Possessive(subject.Gender));
        var sentences = new List<string>();
        foreach (var person in digest.People)
        {
            var p = person.Person;
            sentences.Add(p.Relation is { } relation
                ? His + " " + relation + ", " + p.Name + ", " + p.Predicate() + "."
                : p.Name + " " + p.Predicate() + ".");
            if (person.Memories.Count > 0)
                sentences.Add(He + " remembers " + p.ShortName + ": " + string.Join("; ", person.Memories.Select(m => m.Line(pawn, p))) + ".");
        }
        if (digest.OtherMemories.Count > 0)
            sentences.Add(He + " also remembers: " + string.Join("; ", digest.OtherMemories.Select(m => m.Line(pawn, null))) + ".");
        return string.Join(' ', sentences);
    }

    private static string Condition(PawnDigest digest)
    {
        var pawn = digest.Pawn;
        var subject = pawn.Subject;
        var he = Pronouns.Subject(subject.Gender);
        var He = Pronouns.Capitalize(he);
        var His = Pronouns.Capitalize(Pronouns.Possessive(subject.Gender));
        var sentences = new List<string>();
        if (pawn.HealthState is { } state && !string.Equals(state, "Mobile", StringComparison.Ordinal)) sentences.Add("Now " + he + " is " + PawnDigest.HealthWord(state) + ".");
        if (pawn.MentalState is { } mental) sentences.Add(He + " is in a mental state: " + mental + ".");
        if (pawn.Inspiration is { } inspiration) sentences.Add(He + " is inspired: " + inspiration + ".");
        var standing = digest.Conditions.Where(c => c.When is null).ToList();
        if (standing.Count > 0) sentences.Add(He + " has " + HediffText.List(standing) + ".");
        foreach (var condition in digest.Conditions.Where(c => c.When is not null))
            sentences.Add(He + " has " + condition.Headline + ", gained " + condition.When + ".");
        foreach (var group in digest.Injuries)
            sentences.Add(He + " carries injuries from " + group.By + (group.When is { } when ? ", " + when : "") + ": " + group.List() + ".");
        var mood = pawn.Needs.FirstOrDefault(n => n.Mood);
        if (mood is not null) sentences.Add(His + " mood is at " + CleanPawn.Percent(mood.Percent) + ".");
        var worn = pawn.Apparel.Select(i => i.Headline).ToList();
        var carried = pawn.Equipment.Concat(pawn.Inventory).Select(i => i.Headline).ToList();
        if (worn.Count > 0) sentences.Add(He + " wears " + Join(worn) + ".");
        sentences.Add(carried.Count > 0 ? He + " carries " + Join(carried) + "." : He + " carries no weapon.");
        return string.Join(' ', sentences);
    }

    private static string PersonaLines(PawnDigest digest, Persona persona)
    {
        var subject = digest.Pawn.Subject;
        var he = Pronouns.Subject(subject.Gender);
        var text = new StringBuilder();
        text.Append("Persona of ").Append(subject.FullName).Append(" (how ").Append(he).Append(" behaves when well):\n");
        if (persona.Temperament.Length > 0) text.Append("temperament: ").Append(persona.Temperament).Append('\n');
        if (persona.Speech.Length > 0) text.Append("speech: ").Append(persona.Speech).Append('\n');
        if (persona.Outlook.Length > 0) text.Append("outlook: ").Append(persona.Outlook).Append('\n');
        if (persona.Wants.Length > 0) text.Append("wants: ").Append(persona.Wants).Append('\n');
        if (persona.Fears.Length > 0) text.Append("fears: ").Append(persona.Fears).Append('\n');
        if (persona.Habit.Length > 0) text.Append("habit when able: ").Append(persona.Habit).Append('\n');
        return text.ToString();
    }

    private static string Join(IEnumerable<string> parts)
    {
        var list = parts.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            2 => list[0] + " and " + list[1],
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }

}
