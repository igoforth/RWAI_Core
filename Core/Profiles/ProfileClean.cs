using System.Globalization;
using System.Text.RegularExpressions;

namespace AICore.Profiles;

// The clean pass over the reflected tree, in the order the profile lab's resolver spec gives: restore the defaults
// the serializer omits (a male gender, a 0% need, a skill at 0, a memory gained just now), drop the engine's
// bookkeeping by section and by key, resolve references to names with who they are to the subject, defs to labels
// and rendered text, ticks to ages and periods, and keep an item's fields under the item. Sections the pass does
// not know (a mod's tracker or comp) pass through GenericClean, bounded in depth, length and count.
public sealed partial class ProfileClean
{
    // Top-level sections dropped whole: identity and placement, combat and movement state, player settings and the
    // trackers that hold no story.
    private static readonly HashSet<string> dropped = new(StringComparer.Ordinal)
    {
        "def", "id", "tickDelta", "map", "pos", "rot", "questTags", "spawnedTick", "despawnedTick", "beenRevealed", "targetHolder",
        "lastStudiedTick", "lastSleepDisturbedTick", "deadlifeDustFaction", "kindDef", "becameWorldPawnTickAbs",
        "stances", "infectionVectors", "verbTracker", "natives", "meleeVerbs", "rotationTracker", "pather", "filth", "roping", "drafter",
        "carryTracker", "ownership", "abilities",
        "interactions", "outfits", "drugs", "foodRestriction", "timetable", "playerSettings", "inventoryStock", "workSettings",
        "treeSightings", "thinker", "connections", "styleObserver", "reading", "shambler", "mechanitor", "trader", "training", "learning",
        "creepjoiner", "duplicate", "flight", "guest",
    };

    // Sections the pass reads itself.
    private static readonly HashSet<string> handled = new(StringComparer.Ordinal)
    {
        "name", "gender", "faction", "mindState", "jobs", "apparel", "equipment", "inventory", "story", "ageTracker", "healthTracker",
        "records", "needs", "social", "skills", "ideo", "royalty", "style", "genes", "psychicEntropy", "guilt",
    };

    private readonly IProfileResolver resolver;
    private readonly ProfileSubject subject;
    private readonly List<CleanPerson> people = [];
    private readonly Dictionary<string, CleanPerson> peopleById = new(StringComparer.Ordinal);

    private ProfileClean(IProfileResolver resolver)
    {
        this.resolver = resolver;
        subject = resolver.Subject;
    }

    public static CleanPawn Run(ReflectedNode raw, IProfileResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(resolver);
        return new ProfileClean(resolver).Build(raw);
    }

    private CleanPawn Build(ReflectedNode raw)
    {
        // the subject's relations come first in the people block, whatever the body names first
        foreach (var relation in subject.Relations) _ = PersonFor(relation.LoadId);

        var faction = raw.Text("faction") is { } factionId ? Clean(resolver.Faction(factionId)) : null;
        var story = raw.Child("story");
        var relations = Relations(raw.Child("social"));
        var (hediffs, psylinked) = Hediffs(raw);
        var (needs, memories) = Needs(raw.Child("needs"));
        var (age, chronological) = Ages(raw.Child("ageTracker"));
        return new CleanPawn(
            subject,
            faction,
            StatusLine(),
            people,
            MindState(raw.At("mindState/mentalStateHandler/curState"), DefKind.MentalState),
            MindState(raw.At("mindState/inspirationHandler/curState"), DefKind.Inspiration),
            Job(raw.TextAt("jobs/curJob/def")),
            Items(raw.At("apparel/wornApparel/innerList")),
            Items(raw.At("equipment/equipment/innerList")),
            Items(raw.At("inventory/innerContainer/innerList")),
            Traits(story),
            story?.Text("favoriteColorDef") is { } color ? resolver.Label(DefKind.Color, color) ?? Humanize(color) : null,
            BirthLastName(raw, story),
            Backstory(story?.Text("childhood")),
            Backstory(story?.Text("adulthood")),
            age,
            chronological,
            raw.TextAt("healthTracker/healthState"),
            hediffs,
            Records(raw.At("records/records/vals")),
            needs,
            memories,
            relations,
            Skills(raw.At("skills/skills")),
            Belief(raw.Child("ideo")),
            Titles(raw.At("royalty/titles")),
            Style(raw.Child("style")),
            raw.TextAt("genes/xenotype") is { } xenotype ? resolver.Label(DefKind.Xenotype, xenotype) ?? Humanize(xenotype) : null,
            Genes(raw.Child("genes")),
            Extras(raw, psylinked));
    }

    private CleanPerson? PersonFor(string? loadId)
    {
        if (loadId is null || string.Equals(loadId, "null", StringComparison.Ordinal)) return null;
        if (peopleById.TryGetValue(loadId, out var known)) return known;
        var pawn = Clean(resolver.Pawn(loadId));
        if (pawn is null) return null;
        var relation = pawn.Relation;
        string? kin = null;
        foreach (var subjectRelation in subject.Relations)
        {
            if (!string.Equals(subjectRelation.LoadId, loadId, StringComparison.Ordinal)) continue;
            relation = subjectRelation.Label;
            kin = FamilyRelations.Kin(subjectRelation.Def);
        }
        var person = new CleanPerson(loadId, pawn, relation, PeopleText.Status(pawn, subject.Status == SubjectStatus.Colonist), kin);
        people.Add(person);
        peopleById[loadId] = person;
        return person;
    }

    private static ResolvedFaction? Clean(ResolvedFaction? faction) =>
        faction is null ? null : faction with { Name = Words(faction.Name) ?? faction.Name, Kind = Words(faction.Kind) ?? faction.Kind };

    private static ResolvedPawn? Clean(ResolvedPawn? pawn) =>
        pawn is null ? null : pawn with
        {
            FullName = Words(pawn.FullName) ?? pawn.FullName,
            ShortName = Words(pawn.ShortName) ?? pawn.ShortName,
            Race = Words(pawn.Race),
            Faction = Clean(pawn.Faction),
            KidnappedBy = Words(pawn.KidnappedBy),
            Relation = Words(pawn.Relation),
        };

    private string? StatusLine()
    {
        var sinceStatus = subject.StatusTick is { } tick ? GameTime.Ago(subject.GameTick - tick) : null;
        var line = subject.Status switch
        {
            SubjectStatus.Kidnapped => "kidnapped by " + (subject.CaptorFaction ?? "an unknown faction") + (sinceStatus is null ? "" : " " + sinceStatus) + ", held captive away from the colony",
            SubjectStatus.Prisoner => "a prisoner of " + subject.Colony + (sinceStatus is null ? "" : ", captured " + sinceStatus),
            SubjectStatus.Slave => "a slave of " + subject.Colony,
            SubjectStatus.Guest => "a guest of " + subject.Colony,
            SubjectStatus.Dead => sinceStatus is null ? "dead" : "died " + sinceStatus,
            _ => null,
        };
        if (subject.Mothballed)
        {
            var since = subject.MothballedTick is { } mothballed ? " (last recorded " + GameTime.Ago(subject.GameTick - mothballed) + ")" : "";
            var note = "away from the colony; times below are as last recorded" + since;
            line = line is null ? note : line + "; " + note;
        }
        return line;
    }

    private string? MindState(ReflectedNode? state, DefKind kind)
    {
        if (state is null || state.IsEmpty || state.Text("def") is not { } def) return null;
        return resolver.Label(kind, def) ?? Humanize(def);
    }

    private string? Job(string? def)
    {
        if (def is null) return null;
        var report = resolver.Label(DefKind.Job, def) ?? Humanize(def);
        return report.TrimEnd('.');
    }

    private List<CleanItem> Items(ReflectedNode? list)
    {
        var items = new List<CleanItem>();
        if (list is null) return items;
        foreach (var item in list.Children)
        {
            if (item.Text("def") is not { } def) continue;
            var resolved = resolver.Item(def, item.Text("stuff"));
            var label = Words(resolved?.Label) ?? (item.Text("stuff") is { } stuff ? Humanize(stuff) + " " + Humanize(def) : Humanize(def));
            if (item.Whole("stackCount") is > 1 and var count) label += " x" + count.ToString(CultureInfo.InvariantCulture);
            var max = resolved?.MaxHitPoints ?? item.Whole("health") ?? 100;
            items.Add(new CleanItem(label, item.Text("quality") is { } quality ? Quality(quality) : null, item.Whole("health") ?? max, max));
        }
        return items;
    }

    private List<CleanTrait> Traits(ReflectedNode? story)
    {
        var traits = new List<CleanTrait>();
        if (story is null) return traits;
        foreach (var trait in story.Items("traits/allTraits"))
        {
            if (trait.Text("def") is not { } def) continue;
            var resolved = resolver.Trait(def, trait.Whole("degree") ?? 0);
            var label = Words(resolved?.Label) ?? Humanize(def);
            if (trait.Text("suppressedBy") is not null) label += " (suppressed)";
            traits.Add(new CleanTrait(label, Words(resolved?.Description) ?? ""));
        }
        return traits;
    }

    private static string? BirthLastName(ReflectedNode raw, ReflectedNode? story)
    {
        var birth = story?.Text("birthLastName");
        if (birth is null) return null;
        var last = raw.TextAt("name/last");
        return string.Equals(birth, last, StringComparison.Ordinal) ? null : birth;
    }

    private CleanBackstory? Backstory(string? def)
    {
        if (def is null) return null;
        var resolved = resolver.Backstory(def);
        return resolved is null ? new CleanBackstory(Humanize(def), "") : new CleanBackstory(Words(resolved.Title) ?? Humanize(def), Words(resolved.Description) ?? "");
    }

    private (string Age, string? Chronological) Ages(ReflectedNode? tracker)
    {
        var biological = tracker?.Ticks("ageBiologicalTicks") ?? 0;
        var age = GameTime.Age(biological);
        string? chronological = null;
        if (tracker?.Ticks("birthAbsTicks") is { } birth)
        {
            var lived = subject.TicksAbs - birth;
            if (GameTime.Years(lived) != GameTime.Years(biological)) chronological = GameTime.Age(lived);
        }
        return (age, chronological);
    }

    private (List<CleanHediff> Hediffs, bool Psylinked) Hediffs(ReflectedNode raw)
    {
        var hediffs = new List<CleanHediff>();
        var psylinked = false;
        var knownFor = raw.Ticks("spawnedTick") is { } spawned ? subject.NowTick - spawned : (long?)null;
        foreach (var hediff in raw.Items("healthTracker/hediffSet/hediffs"))
        {
            if (hediff.Text("def") is not { } def) continue;
            if (def.StartsWith("PsychicAmplifier", StringComparison.Ordinal)) psylinked = true;
            var resolved = resolver.Hediff(def, hediff.Real("severity") ?? 0);
            var label = Words(resolved?.Label) ?? Humanize(def);
            if (Words(resolved?.Stage) is { } stage && !string.Equals(stage, label, StringComparison.Ordinal)) label += " (" + stage + ")";
            var part = hediff.At("part") is { } partNode && partNode.Text("body") is { } body && partNode.Whole("index") is { } index
                ? partNode.Text("customLabel") ?? resolver.BodyPart(body, index)
                : null;
            var injury = hediff.TypeName is "Hediff_Injury" or "Hediff_MissingPart" || hediff.Text("combatLogText") is not null;
            var age = hediff.Ticks("ageTicks") ?? 0;
            var sinceMade = resolved?.Chronic == true || (knownFor is { } known && age >= known - GameTime.TicksPerHour);
            var attacker = hediff.Text("combatLogEntry") is { } entry ? resolver.Attacker(entry) : null;
            var by = attacker is null ? null : PersonFor(attacker.LoadId) ?? PersonFor(attacker.LoadId);
            var source = hediff.Text("sourceLabel") is { } sourceLabel
                ? (hediff.Text("sourceToolLabel") is { } tool ? sourceLabel + " (" + tool + ")" : sourceLabel)
                : null;
            hediffs.Add(new CleanHediff(label, part, injury, sinceMade ? null : WhenAgo(age), age, Plain(hediff.Text("combatLogText")), by?.LoadId, by?.Name, source));
        }
        return (hediffs, psylinked);
    }

    private List<CleanRecord> Records(ReflectedNode? vals)
    {
        var records = new List<CleanRecord>();
        if (vals is null) return records;
        var defs = resolver.RecordDefs;
        for (var i = 0; i < vals.Children.Count && i < defs.Count; i++)
        {
            if (!double.TryParse(vals.Children[i].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) continue;
            var def = defs[i];
            if (!RecordRule.Keep(def.Def, def.IsTime, value)) continue;
            var text = def.IsTime ? GameTime.Span((long)value)
                : Math.Abs(value - Math.Round(value)) < 0.05 ? Math.Round(value).ToString(CultureInfo.InvariantCulture)
                : value.ToString("0.0", CultureInfo.InvariantCulture);
            records.Add(new CleanRecord(def.Def, def.Label, text, value));
        }
        return records;
    }

    private (List<CleanNeed> Needs, List<CleanMemory> Memories) Needs(ReflectedNode? tracker)
    {
        var needs = new List<CleanNeed>();
        var memories = new List<CleanMemory>();
        if (tracker is null) return (needs, memories);
        foreach (var need in tracker.Items("needs"))
        {
            if (need.Text("def") is not { } def) continue;
            var mood = string.Equals(def, "Mood", StringComparison.Ordinal);
            needs.Add(new CleanNeed(resolver.Label(DefKind.Need, def) ?? Humanize(def), (int)Math.Round((need.Real("curLevel") ?? 0) * 100), mood));
            if (mood) memories.AddRange(Memories(need.Items("thoughts/memories/memories")));
        }
        return (needs, memories);
    }

    private IEnumerable<CleanMemory> Memories(IReadOnlyList<ReflectedNode> list)
    {
        foreach (var memory in list)
        {
            if (memory.Text("def") is not { } def) continue;
            var cumulative = string.Equals(memory.TypeName, "Thought_MemorySocialCumulative", StringComparison.Ordinal);
            var thought = resolver.Thought(def);
            var label = Words(thought?.Label) ?? Humanize(def);
            var about = PersonFor(memory.Text("otherPawn"));
            if (about is null && memory.Whole("targetThingID") is { } target && resolver.CorpseOf(target) is { } corpse) about = PersonFor(corpse.LoadId);
            string? aboutName = about?.Name;
            if (about is not null && label.Contains("{0}", StringComparison.Ordinal))
            {
                label = label.Replace("{0}", about.ShortName, StringComparison.Ordinal);
                aboutName = null;
            }
            var mood = (int)Math.Round((thought?.BaseMoodEffect ?? 0) * (memory.Real("moodPowerFactor") ?? 1));
            var opinion = (int)Math.Round(memory.Real("opinionOffset") ?? 0);
            var age = memory.Ticks("age") ?? 0;
            var when = cumulative ? null : age == 0 ? "just now" : WhenAgo(age);
            var precept = memory.Text("sourcePrecept") is { } preceptId ? resolver.Precept(preceptId) : null;
            yield return new CleanMemory(def, label, about?.LoadId, aboutName, mood, opinion, when, age, cumulative, IsLoss(def), precept);
        }
    }

    private List<CleanRelation> Relations(ReflectedNode? social)
    {
        var relations = new List<CleanRelation>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relation in social?.Items("directRelations") ?? [])
        {
            if (relation.Text("def") is not { } def || PersonFor(relation.Text("otherPawn")) is not { } person) continue;
            _ = listed.Add(person.LoadId);
            relations.Add(new CleanRelation(resolver.Relation(def, person.Gender) ?? Humanize(def), person.Name, person.LoadId, false));
        }
        foreach (var relation in social?.Items("virtualRelations") ?? [])
        {
            if (relation.Text("def") is not { } def || relation.Text("record") is not { } recordId || resolver.RelationshipRecord(recordId) is not { } record) continue;
            relations.Add(new CleanRelation(resolver.Relation(def, record.Gender) ?? Humanize(def), record.Name, null, true, FamilyRelations.Kin(def)));
        }
        foreach (var relation in subject.Relations)
        {
            if (listed.Contains(relation.LoadId) || PersonFor(relation.LoadId) is not { } person) continue;
            _ = listed.Add(relation.LoadId);
            relations.Add(new CleanRelation(relation.Label, person.Name, person.LoadId, false));
        }
        return relations;
    }

    private List<CleanSkill> Skills(ReflectedNode? list)
    {
        var skills = new List<CleanSkill>();
        if (list is null) return skills;
        foreach (var skill in list.Children)
        {
            if (skill.Text("def") is not { } def) continue;
            var resolved = resolver.Skill(def);
            var passion = skill.Text("passion") switch
            {
                "Minor" => "minor",
                "Major" => "major",
                { } other => Humanize(other),
                null => null,
            };
            skills.Add(new CleanSkill(resolved?.Label ?? Humanize(def), skill.Whole("level") ?? 0, passion, resolved?.Disabled ?? false));
        }
        return skills;
    }

    private CleanBelief? Belief(ReflectedNode? ideo)
    {
        if (ideo?.Text("ideo") is not { } id) return null;
        var resolved = resolver.Ideo(id);
        var certainty = (int)Math.Round((ideo.Real("certainty") ?? 0) * 100);
        return resolved is null ? new CleanBelief(id, [], certainty) : new CleanBelief(resolved.Name, resolved.Memes, certainty);
    }

    private List<string> Titles(ReflectedNode? list)
    {
        var titles = new List<string>();
        if (list is null) return titles;
        foreach (var title in list.Children)
        {
            if (title.Text("def") is not { } def) continue;
            var label = resolver.Label(DefKind.Title, def) ?? Humanize(def);
            if (title.Text("faction") is { } factionId && resolver.Faction(factionId) is { } faction) label += " of " + faction.Name;
            titles.Add(label);
        }
        return titles;
    }

    private List<CleanStyle> Style(ReflectedNode? style)
    {
        var styles = new List<CleanStyle>();
        if (style is null) return styles;
        if (style.Text("beardDef") is { } beard && !beard.StartsWith("NoBeard", StringComparison.Ordinal))
            styles.Add(new CleanStyle("beard", resolver.Label(DefKind.Beard, beard) ?? Humanize(beard)));
        foreach (var slot in new[] { "faceTattoo", "bodyTattoo" })
        {
            if (style.Text(slot) is { } tattoo && !tattoo.StartsWith("NoTattoo", StringComparison.Ordinal))
                styles.Add(new CleanStyle(slot, resolver.Label(DefKind.Tattoo, tattoo) ?? Humanize(tattoo)));
        }
        return styles;
    }

    private List<string> Genes(ReflectedNode? genes)
    {
        var labels = new List<string>();
        if (genes is null) return labels;
        foreach (var list in new[] { "xenogenes", "endogenes" })
        {
            foreach (var gene in genes.Items(list))
            {
                if (gene.Text("def") is not { } def) continue;
                var resolved = resolver.Gene(def);
                if (resolved is null) labels.Add(Humanize(def));
                else if (!resolved.Cosmetic) labels.Add(resolved.Label);
            }
        }
        return labels;
    }

    private List<ReflectedNode> Extras(ReflectedNode raw, bool psylinked)
    {
        var extras = new List<ReflectedNode>();
        if (psylinked && raw.Real("psychicEntropy/currentPsyfocus") is { } psyfocus)
            extras.Add(ReflectedNode.Leaf("psyfocus", CleanPawn.Percent((int)Math.Round(psyfocus * 100))));
        if (raw.Child("guilt") is { } guilt && guilt.Whole("ticksUntilInnocent") is > 0)
            extras.Add(ReflectedNode.Leaf("guilt", "guilty of a crime against the colony"));
        foreach (var section in raw.Children)
        {
            if (dropped.Contains(section.Name) || handled.Contains(section.Name)) continue;
            if (GenericClean.Clean(section, resolver, 0) is { } cleaned) extras.Add(cleaned);
        }
        return extras;
    }

    // The game's death and loss memory families (KnowColonistDied, MyBrotherLost, ColonistLost, ...) by their names.
    private static bool IsLoss(string def) => def.EndsWith("Died", StringComparison.Ordinal) || def.EndsWith("Lost", StringComparison.Ordinal) || def.Contains("Death", StringComparison.Ordinal);

    private string WhenAgo(long age) => subject.Dead ? (age < GameTime.TicksPerHour ? "less than an hour" : GameTime.Span(age)) + " before death" : GameTime.Ago(age);

    private static string Quality(string quality) => quality switch
    {
        "Awful" => "awful",
        "Poor" => "poor",
        "Normal" => "normal",
        "Good" => "good",
        "Excellent" => "excellent",
        "Masterwork" => "masterwork",
        "Legendary" => "legendary",
        _ => Humanize(quality),
    };

    // A def name as words when no label is known: "Hair_DarkSaturatedReddish" reads "hair dark saturated reddish".
    public static string Humanize(string defName)
    {
        ArgumentNullException.ThrowIfNull(defName);
        var spaced = HumanizeRegex().Replace(defName.Replace('_', ' '), " ${upper}");
        var words = spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select(w => w.Length > 1 && w.All(char.IsUpper) ? w : char.ToLowerInvariant(w[0]) + w[1..]));
    }

    // A game string without its rich-text tags (<color=...>, </color>, (*Tag)...(/Tag)); null when nothing is left.
    public static string? Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plain = TagRegex().Replace(text, "").Trim();
        return plain.Length == 0 ? null : plain;
    }

    // Plain, for labels and prose the resolver hands back: the game's label tags never reach the clean model.
    private static string? Words(string? text) => Plain(text);

    [GeneratedRegex(@"(?<=[a-z0-9])(?<upper>[A-Z])", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex HumanizeRegex();

    [GeneratedRegex(@"<[^>]+>|\(\*[^)]*\)|\(/[^)]*\)", RegexOptions.None, 1000)]
    private static partial Regex TagRegex();
}

// The bounded cleanup of a subtree the pass does not know: nulls and empties dropped, Class attributes dropped,
// references to pawns, factions and ideoligions resolved, strings clipped, lists cut, depth limited.
public static partial class GenericClean
{
    public const int MaxDepth = 4;
    public const int MaxItems = 12;
    public const int MaxStringLength = 300;

    public static ReflectedNode? Clean(ReflectedNode node, IProfileResolver resolver, int depth)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(resolver);
        if (depth > MaxDepth || node.IsEmpty) return null;
        if (node.IsLeaf)
        {
            var value = node.Value ?? "";
            if (value.Length > MaxStringLength) value = value[..MaxStringLength].TrimEnd() + "...";
            return ReflectedNode.Leaf(node.Name, Resolve(value, resolver));
        }
        var children = new List<ReflectedNode>();
        foreach (var child in node.Children)
        {
            if (Clean(child, resolver, depth + 1) is { } cleaned) children.Add(cleaned);
        }
        if (children.Count == 0) return null;
        if (node.IsList && children.Count > MaxItems)
        {
            var more = children.Count - MaxItems;
            children = [.. children.Take(MaxItems), ReflectedNode.Item("and " + more.ToString(CultureInfo.InvariantCulture) + " more")];
        }
        return ReflectedNode.Branch(node.Name, children);
    }

    private static string Resolve(string value, IProfileResolver resolver)
    {
        if (!ReferenceRegex().IsMatch(value)) return value;
        if (value.StartsWith("Thing_", StringComparison.Ordinal)) return resolver.Pawn(value)?.FullName ?? value;
        if (value.StartsWith("Faction_", StringComparison.Ordinal)) return resolver.Faction(value)?.Name ?? value;
        return resolver.Ideo(value)?.Name ?? value;
    }

    [GeneratedRegex(@"^(?:Thing|Faction|Ideo)_\w+$", RegexOptions.ExplicitCapture, 1000)]
    private static partial Regex ReferenceRegex();
}
