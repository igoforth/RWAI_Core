using System.Globalization;
using System.Text;

namespace AICore.Profiles;

// A memory as the digest states it: memories with the same label about the same person merged (the count is how
// often the first of them recurred), the newest date kept, and the effects as directions rather than numbers.
public sealed record DigestMemory(string Def, string Label, string? AboutLoadId, int Count, string? When, int Mood, int Opinion, long AgeTicks, bool Loss, bool Cumulative)
{
    public string Line(CleanPawn pawn, CleanPerson? about)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        var parts = new List<string>();
        if (Cumulative) parts.Add("ongoing");
        else if (Count == 2) parts.Add("twice");
        else if (Count > 2) parts.Add(Count.ToString(CultureInfo.InvariantCulture) + " times");
        var his = Pronouns.Possessive(pawn.Subject.Gender);
        if (Mood > 0) parts.Add("lifted " + his + " mood");
        else if (Mood < 0) parts.Add("weighed on " + his + " mood");
        if (about is not null)
        {
            var them = Pronouns.Objective(about.Gender);
            if (Opinion > 0) parts.Add("warmed " + pawn.Subject.ShortName + " to " + them);
            else if (Opinion < 0) parts.Add("turned " + pawn.Subject.ShortName + " against " + them);
        }
        if (When is { } when) parts.Add(when);
        var label = MemoryVoice.ThirdPerson(Label, pawn.Subject.Gender);
        return parts.Count == 0 ? label : label + " (" + string.Join(", ", parts) + ")";
    }
}

// Injuries by who or what caused them ("Légua Tolcroi", "a short bow", "an unknown cause"), dated by the oldest.
public sealed record InjuryGroup(string? ByLoadId, string By, string? When, IReadOnlyList<CleanHediff> Injuries)
{
    public string List() => HediffText.List(Injuries);
}

// A person in the digest: who they are, what the subject remembers of them, what they did to the subject, and the
// code-computed summary the persona grammar carries in brackets after the name.
public sealed record DigestPerson(CleanPerson Person, IReadOnlyList<DigestMemory> Memories, InjuryGroup? Injuries, string Summary);

// The clean representation regrouped for the persona call: identity, backstories, traits, skills, belief, condition,
// injuries by attacker, gear, and people with their memories. The lab found the grouping mattered more to the 2B
// than any prompt wording.
public sealed record PawnDigest(
    CleanPawn Pawn,
    IReadOnlyList<DigestPerson> People,
    IReadOnlyList<CleanHediff> Conditions,
    IReadOnlyList<InjuryGroup> Injuries,
    IReadOnlyList<DigestMemory> OtherMemories,
    long? TimeAsColonistTicks)
{
    public const string TimeAsColonistRecord = "TimeAsColonistOrColonyAnimal";

    public static PawnDigest From(CleanPawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        var merged = Merge(pawn.Memories);
        var injuries = GroupInjuries(pawn);
        var people = new List<DigestPerson>();
        foreach (var person in pawn.People)
        {
            var memories = merged.Where(m => string.Equals(m.AboutLoadId, person.LoadId, StringComparison.Ordinal)).ToList();
            var group = injuries.Find(g => string.Equals(g.ByLoadId, person.LoadId, StringComparison.Ordinal));
            people.Add(new DigestPerson(person, memories, group, Summary(pawn, person, memories, group)));
        }
        var colonist = pawn.Records.FirstOrDefault(r => string.Equals(r.Def, TimeAsColonistRecord, StringComparison.Ordinal));
        return new PawnDigest(
            pawn,
            people,
            [.. pawn.Hediffs.Where(h => !h.Injury)],
            injuries,
            [.. merged.Where(m => m.AboutLoadId is null)],
            colonist is null ? null : (long)colonist.Raw);
    }

    // Memories with the same label about the same person merge (the game pairs an opinion memory with a mood one
    // under one label, "insulted" and "insulted"); the count follows the first def, the date is the newest.
    private static List<DigestMemory> Merge(IReadOnlyList<CleanMemory> memories)
    {
        var merged = new List<DigestMemory>();
        foreach (var memory in memories)
        {
            var index = merged.FindIndex(m => string.Equals(m.Label, memory.Label, StringComparison.Ordinal)
                && string.Equals(m.AboutLoadId, memory.AboutLoadId, StringComparison.Ordinal));
            if (index < 0)
            {
                merged.Add(new DigestMemory(memory.Def, memory.Label, memory.AboutLoadId, 1, memory.When, memory.Mood, memory.Opinion, memory.AgeTicks, memory.Loss, memory.Cumulative));
                continue;
            }
            var existing = merged[index];
            var newer = memory.AgeTicks < existing.AgeTicks;
            merged[index] = existing with
            {
                Count = existing.Count + (string.Equals(existing.Def, memory.Def, StringComparison.Ordinal) ? 1 : 0),
                When = newer ? memory.When : existing.When,
                AgeTicks = Math.Min(existing.AgeTicks, memory.AgeTicks),
                Mood = existing.Mood + memory.Mood,
                Opinion = existing.Opinion + memory.Opinion,
                Loss = existing.Loss || memory.Loss,
                Cumulative = existing.Cumulative && memory.Cumulative,
            };
        }
        return merged;
    }

    private static List<InjuryGroup> GroupInjuries(CleanPawn pawn)
    {
        var groups = new List<InjuryGroup>();
        foreach (var injury in pawn.Hediffs.Where(h => h.Injury))
        {
            var by = injury.ByName ?? (injury.Source is { } source ? PeopleText.Article(source) + source : "an unknown cause");
            var index = groups.FindIndex(g => string.Equals(g.ByLoadId, injury.ByLoadId, StringComparison.Ordinal) && string.Equals(g.By, by, StringComparison.Ordinal));
            if (index < 0)
            {
                groups.Add(new InjuryGroup(injury.ByLoadId, by, injury.When, [injury]));
                continue;
            }
            var group = groups[index];
            var oldest = group.Injuries.Max(i => i.AgeTicks);
            groups[index] = group with
            {
                Injuries = [.. group.Injuries, injury],
                When = injury.AgeTicks > oldest ? injury.When : group.When,
            };
        }
        return groups;
    }

    // "fellow colonist, dead; mixed memories, mostly bitter; the loss weighed on him": the code counts, the model
    // only phrases the attitude.
    private static string Summary(CleanPawn pawn, CleanPerson person, List<DigestMemory> memories, InjuryGroup? injuries)
    {
        var him = Pronouns.Objective(pawn.Subject.Gender);
        var they = Pronouns.Subject(person.Gender);
        var parts = new List<string> { person.Relation is { } relation ? relation + ", " + person.Status : person.Status };
        // ongoing small talk counts as fond even when it rounds to nothing
        var fond = memories.Count(m => m.Opinion > 0 || (m.Cumulative && m.Opinion == 0));
        var bitter = memories.Count(m => m.Opinion < 0);
        var loss = memories.Exists(m => m.Loss);
        if (fond + bitter == 0 && !loss && injuries is null) parts.Add("no memories");
        else if (fond > 0 && bitter == 0) parts.Add("fond memories");
        else if (bitter > 0 && fond == 0) parts.Add("bitter memories");
        else if (fond + bitter > 0) parts.Add("mixed memories, " + (fond > bitter ? "mostly fond" : bitter > fond ? "mostly bitter" : "fond and bitter alike"));
        if (loss) parts.Add("the loss weighed on " + him);
        if (injuries is not null) parts.Add(they + " injured " + him);
        return string.Join("; ", parts);
    }

    // The labelled text block the persona call reads.
    public string Render()
    {
        var subject = Pawn.Subject;
        var he = Pronouns.Subject(subject.Gender);
        var text = new StringBuilder();
        text.Append(subject.FullName).Append(" (called ").Append(subject.ShortName).Append("), ").Append(Pronouns.GenderLabel(subject.Gender))
            .Append(", ").Append(Pawn.Age).Append(" old");
        if (Pawn.ChronologicalAge is { } chronological) text.Append(" (").Append(chronological).Append(" since birth)");
        if (TimeAsColonistTicks is { } colonistTicks && colonistTicks > 0) text.Append(", a colonist of ").Append(subject.Colony).Append(" for ").Append(GameTime.Span(colonistTicks));
        else if (Pawn.Faction is { } faction) text.Append(", of ").Append(PeopleText.Describe(faction));
        text.Append(".\n");
        if (Pawn.StatusLine is { } status) text.Append("Status: ").Append(Pronouns.Capitalize(status)).Append(".\n");
        if (Pawn.Childhood is { } childhood) text.Append("Childhood: ").Append(childhood.Line()).Append('\n');
        if (Pawn.Adulthood is { } adulthood) text.Append("Adulthood: ").Append(adulthood.Line()).Append('\n');
        if (Pawn.Traits.Count > 0)
        {
            text.Append("Traits:\n");
            foreach (var trait in Pawn.Traits) text.Append("- ").Append(trait.Label).Append(": ").Append(trait.Description).Append('\n');
        }
        text.Append("Skills: ").Append(SkillsLine()).Append('\n');
        if (Pawn.Belief is { } belief) text.Append("Belief: ").Append(belief.Line()).Append(", certainty ").Append(CleanPawn.Percent(belief.CertaintyPercent)).Append('\n');
        text.Append("Condition: ").Append(ConditionLine()).Append('\n');
        foreach (var group in Injuries) text.Append("Injuries from ").Append(group.By).Append(group.When is { } when ? ", " + when : "").Append(": ").Append(group.List()).Append('\n');
        if (GearLine() is { } gear) text.Append("Gear: ").Append(gear).Append('\n');
        if (Pawn.Records.Count > 0) text.Append("Records: ").AppendJoin(", ", Pawn.Records.Select(r => r.Label + " " + r.Value)).Append('\n');
        if (OtherMemories.Count > 0) text.Append("Other memories: ").AppendJoin("; ", OtherMemories.Select(m => m.Line(Pawn, null))).Append('\n');
        if (People.Count > 0)
        {
            text.Append("People:\n");
            foreach (var person in People)
            {
                text.Append("- ").Append(person.Person.Line()).Append('\n');
                if (person.Memories.Count > 0)
                    text.Append("  memories: ").AppendJoin("; ", person.Memories.Select(m => m.Line(Pawn, person.Person))).Append('\n');
                if (person.Injuries is { } injuries)
                    text.Append("  injured ").Append(Pronouns.Objective(subject.Gender)).Append(injuries.When is { } when ? " " + when : "").Append(": ").Append(injuries.List()).Append('\n');
            }
        }
        _ = he;
        return text.ToString();
    }

    public string SkillsLine()
    {
        var skills = string.Join(", ", Pawn.Skills.Select(s => s.Line().Replace(": ", " ", StringComparison.Ordinal)));
        return Pawn.Subject.IncapableOf.Count == 0 ? skills : skills + "; incapable of " + string.Join(", ", Pawn.Subject.IncapableOf);
    }

    public string ConditionLine()
    {
        var parts = new List<string>();
        if (Pawn.HealthState is { } state) parts.Add(HealthWord(state));
        if (Pawn.MentalState is { } mental) parts.Add("in a mental state: " + mental);
        if (Pawn.Inspiration is { } inspiration) parts.Add("inspired: " + inspiration);
        var dated = Conditions.Where(c => c.When is not null).Select(c => c.Headline + " (gained " + c.When + ")");
        var standing = Conditions.Where(c => c.When is null).ToList();
        if (standing.Count > 0) parts.Add(HediffText.List(standing));
        parts.AddRange(dated);
        var mood = Pawn.Needs.FirstOrDefault(n => n.Mood);
        if (mood is not null) parts.Add("mood " + CleanPawn.Percent(mood.Percent));
        return parts.Count == 0 ? "well" : string.Join("; ", parts);
    }

    public string? GearLine()
    {
        var items = Pawn.Apparel.Concat(Pawn.Equipment).Concat(Pawn.Inventory).Select(i => i.Describe()).ToList();
        return items.Count == 0 ? null : string.Join(", ", items);
    }

    public static string HealthWord(string healthState) => healthState switch
    {
        "Down" => "downed",
        "Dead" => "dead",
        "Mobile" => "up and about",
        _ => Pronouns.Capitalize(healthState),
    };
}
