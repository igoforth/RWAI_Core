using System.Globalization;
using System.Text.Json.Nodes;
using AICore.Profiles;

namespace AICore.Tests;

// The profile resolver over the New Tribe2 fixture: the three pawns the profile lab used (Cheda Hummingbird, a
// downed colonist; Treseapeco Lavexaga, kidnapped; Roznovo Lavivon, a dead raider), the pawns, factions, ideos and
// log entries their data names, and every def they reference, mined from the save and the game's Data folder into
// Fixtures/NewTribe2.json. It answers what the mod's resolver answers from the live game.
public sealed class ProfileFixture : IProfileResolver
{
    public const string Cheda = "Thing_Human711";
    public const string Lavexaga = "Thing_Human717";
    public const string Lavivon = "Thing_Human38925";

    private static readonly Lazy<JsonNode> data = new(() => JsonNode.Parse(File.ReadAllText(Path("NewTribe2.json")))!);

    // The game picks a pawn's short name (NameTriple.Nick) from the first or last name; the fixture fixes the lab's.
    private static readonly Dictionary<string, string> shortNames = new(StringComparer.Ordinal)
    {
        [Cheda] = "Cheda",
        [Lavexaga] = "Treseapeco",
        [Lavivon] = "Lavivon",
        ["Thing_Human713"] = "Zebra",
        ["Thing_Human715"] = "Tolcroi",
        ["Thing_Human709"] = "Goshawk",
        ["Thing_Human718"] = "BB",
        ["Thing_Human38921"] = "Bowman",
    };

    // Who holds whom: the save's faction manager knows it, the pawn's XML does not.
    private static readonly Dictionary<string, string> kidnappedBy = new(StringComparer.Ordinal) { [Lavexaga] = "Faction_6" };

    private static readonly Dictionary<string, string> workTagLabels = new(StringComparer.Ordinal)
    {
        ["Violent"] = "violent", ["ManualDumb"] = "dumb labor", ["ManualSkilled"] = "skilled labor", ["Intellectual"] = "intellectual",
        ["Caring"] = "caring", ["Social"] = "social", ["Animals"] = "animals", ["Artistic"] = "artistic", ["Crafting"] = "crafting",
        ["Cooking"] = "cooking", ["Firefighting"] = "firefighting", ["Cleaning"] = "cleaning", ["Hauling"] = "hauling",
        ["PlantWork"] = "plant work", ["Mining"] = "mining", ["Shooting"] = "shooting", ["Commoner"] = "commoner",
    };

    private readonly string subjectId;
    private readonly HashSet<string> disabledWork;
    private readonly Func<ResolvedPawn, ResolvedPawn> adjust;

    // adjust rewrites a resolved pawn, for a case the save does not hold.
    public ProfileFixture(string subjectId, Func<ResolvedPawn, ResolvedPawn>? adjust = null)
    {
        this.subjectId = subjectId;
        this.adjust = adjust ?? (pawn => pawn);
        disabledWork = DisabledWork(subjectId);
        Subject = BuildSubject();
        RecordDefs = [.. Data["recordOrder"]!.AsArray().Select(n => (string)n!).Select(def => new ResolvedRecordDef(def, (string)Data["records"]![def]!["label"]!, string.Equals((string?)Data["records"]![def]!["type"], "Time", StringComparison.Ordinal)))];
    }

    public static string Path(string file) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", file);

    public static string Xml(string name) => File.ReadAllText(Path(name + ".xml"));

    private static JsonNode Data => data.Value;

    public ProfileSubject Subject { get; }

    public IReadOnlyList<ResolvedRecordDef> RecordDefs { get; }

    public ResolvedPawn? Pawn(string loadId)
    {
        if (Data["pawns"]![loadId] is not { } pawn) return null;
        var humanlike = string.Equals((string?)pawn["def"], "Human", StringComparison.Ordinal);
        var factionId = (string?)pawn["faction"];
        var faction = factionId is null ? null : Faction(factionId);
        var dead = string.Equals((string?)pawn["healthState"], "Dead", StringComparison.Ordinal) || (bool?)pawn["inWorldDead"] == true;
        var world = pawn["becameWorldPawnTickAbs"] is not null;
        return adjust(new ResolvedPawn(
            loadId,
            FullName(pawn),
            ShortName(loadId, pawn),
            Gender((string?)pawn["gender"]),
            humanlike,
            humanlike ? null : Label(DefKind.PawnKind, (string)pawn["def"]!),
            dead,
            humanlike && faction?.Stance == FactionStance.Player && (!world || dead),
            !humanlike && faction?.Stance == FactionStance.Player && (!world || dead),
            world,
            faction,
            kidnappedBy.TryGetValue(loadId, out var captor) ? Faction(captor)?.Name : null,
            RelationLabel(subjectId, loadId)?.Label));
    }

    public ResolvedPawn? CorpseOf(int thingIdNumber)
    {
        foreach (var (_, corpse) in Data["corpses"]!.AsObject())
        {
            if ((int?)corpse!["thingIdNumber"] == thingIdNumber && (string?)corpse["innerPawn"] is { } inner) return Pawn(inner);
        }
        return null;
    }

    public ResolvedPawn? Attacker(string logEntryId) => Data["logEntries"]![logEntryId]?["initiator"] is { } initiator ? Pawn((string)initiator!) : null;

    public ResolvedFaction? Faction(string loadId)
    {
        if (Data["factions"]![loadId] is not { } faction) return null;
        var stance = (bool?)faction["isPlayer"] == true ? FactionStance.Player
            : (string?)faction["toPlayer"]?["kind"] switch { "Hostile" => FactionStance.Hostile, "Ally" => FactionStance.Ally, _ => FactionStance.Neutral };
        return new ResolvedFaction((string)faction["name"]!, (string)faction["defLabel"]!, stance);
    }

    public ResolvedIdeo? Ideo(string loadId) => Data["ideos"]![loadId] is { } ideo
        ? new ResolvedIdeo((string)ideo["name"]!, [.. ideo["memeLabels"]!.AsArray().Select(n => (string)n!)])
        : null;

    public string? Precept(string loadId) => Data["precepts"]![loadId] is { } precept ? (string)precept["issueLabel"]! + ": " + (string)precept["label"]! : null;

    public ResolvedRecord? RelationshipRecord(string loadId) => Data["relationshipRecords"]![loadId] is { } record
        ? new ResolvedRecord((string)record["name"]!, Gender((string?)record["gender"]))
        : null;

    public string? Label(DefKind kind, string defName)
    {
        var def = Def(kind switch
        {
            DefKind.Need => "NeedDef",
            DefKind.Job => "JobDef",
            DefKind.Gene => "GeneDef",
            DefKind.Xenotype => "XenotypeDef",
            DefKind.Color => "ColorDef",
            DefKind.Beard => "BeardDef",
            DefKind.Tattoo => "TattooDef",
            DefKind.PawnKind => "PawnKindDef",
            DefKind.MentalState => "MentalStateDef",
            DefKind.Inspiration => "InspirationDef",
            DefKind.Title => "RoyalTitleDef",
            _ => "",
        }, defName);
        return kind == DefKind.Job ? (string?)def?["reportString"] : (string?)def?["label"];
    }

    public string? Relation(string defName, PawnGender otherGender)
    {
        if (Data["relations"]![defName] is not { } relation) return null;
        return otherGender == PawnGender.Female && (string?)relation["labelFemale"] is { } female ? female : (string?)relation["label"];
    }

    public ResolvedBackstory? Backstory(string defName)
    {
        if (Def("BackstoryDef", defName) is not { } def) return null;
        var title = Subject.Gender == PawnGender.Female && (string?)def["titleFemale"] is { } female ? female : (string)def["title"]!;
        return new ResolvedBackstory(title, Render((string?)def["description"] ?? ""));
    }

    public ResolvedTrait? Trait(string defName, int degree)
    {
        if (Def("TraitDef", defName) is not { } def) return null;
        var degrees = def["degreeDatas"]?.AsArray() ?? [];
        var degreeData = degrees.FirstOrDefault(d => Number(d!["degree"]) == degree) ?? degrees.FirstOrDefault();
        if (degreeData is null) return null;
        return new ResolvedTrait((string)degreeData["label"]!, Render((string?)degreeData["description"] ?? (string?)def["description"] ?? ""));
    }

    public ResolvedHediff? Hediff(string defName, double severity)
    {
        if (Def("HediffDef", defName) is not { } def) return null;
        var label = (string?)def["label"] ?? ProfileClean.Humanize(defName);
        string? stage = null;
        foreach (var candidate in def["stages"]?.AsArray() ?? [])
        {
            var min = double.TryParse((string?)candidate!["minSeverity"], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
            if (severity >= min) stage = (string?)candidate["label"];
        }
        if (string.IsNullOrEmpty(stage) || string.Equals(stage, label, StringComparison.Ordinal)) stage = null;
        return new ResolvedHediff(label, stage, string.Equals((string?)def["chronic"], "true", StringComparison.OrdinalIgnoreCase));
    }

    public string? BodyPart(string bodyDef, int index)
    {
        var parts = Data["bodies"]![bodyDef]?.AsArray();
        if (parts is null || index < 0 || index >= parts.Count) return null;
        return (string?)parts[index]!["customLabel"] ?? (string?)parts[index]!["label"];
    }

    public ResolvedThought? Thought(string defName)
    {
        if (Def("ThoughtDef", defName) is not { } def) return null;
        var stage = def["stages"]?.AsArray().FirstOrDefault();
        if (stage is null) return null;
        var mood = double.TryParse((string?)stage["baseMoodEffect"], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
        return new ResolvedThought((string?)stage["label"] ?? ProfileClean.Humanize(defName), (string?)stage["description"], mood);
    }

    public ResolvedSkill? Skill(string defName)
    {
        if (Data["skills"]![defName] is not { } skill) return null;
        var disabling = skill["disablingWorkTags"] switch
        {
            JsonArray array => array.Select(n => (string)n!),
            JsonValue value => ((string)value!).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            _ => [],
        };
        return new ResolvedSkill((string)skill["skillLabel"]!, disabling.Any(disabledWork.Contains));
    }

    public ResolvedItem? Item(string defName, string? stuffDef)
    {
        if (Def("ThingDef", defName) is not { } def) return null;
        var label = (string)def["label"]!;
        var max = int.TryParse((string?)def["statBases"]?["MaxHitPoints"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hp) ? hp : 100;
        if (stuffDef is not null && Def("ThingDef", stuffDef) is { } stuff)
        {
            label = ((string?)stuff["stuffProps"]?["stuffAdjective"] ?? (string)stuff["label"]!) + " " + label;
            if (double.TryParse((string?)stuff["stuffProps"]?["statFactors"]?["MaxHitPoints"], NumberStyles.Float, CultureInfo.InvariantCulture, out var factor)) max = (int)Math.Round(max * factor);
        }
        return new ResolvedItem(label, max);
    }

    public ResolvedGene? Gene(string defName)
    {
        if (Def("GeneDef", defName) is not { } def) return null;
        return new ResolvedGene((string)def["label"]!, ((string?)def["displayCategory"] ?? "").StartsWith("Cosmetic", StringComparison.Ordinal));
    }

    private ProfileSubject BuildSubject()
    {
        var pawn = Data["pawns"]![subjectId]!;
        var gameTick = (long)Data["ticksGame"]!;
        var dead = string.Equals((string?)pawn["healthState"], "Dead", StringComparison.Ordinal);
        var despawned = long.TryParse((string?)pawn["despawnedTick"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tick) && tick >= 0 ? tick : (long?)null;
        var status = dead ? SubjectStatus.Dead
            : kidnappedBy.ContainsKey(subjectId) ? SubjectStatus.Kidnapped
            : Faction((string)pawn["faction"]!)?.Stance == FactionStance.Player ? SubjectStatus.Colonist
            : SubjectStatus.Stranger;
        var incapable = disabledWork.Select(tag => workTagLabels.TryGetValue(tag, out var label) ? label : ProfileClean.Humanize(tag)).ToList();
        return new ProfileSubject(
            subjectId,
            FullName(pawn),
            ShortName(subjectId, pawn),
            Gender((string?)pawn["gender"]),
            gameTick,
            gameTick + (long)Data["gameStartAbsTick"]!,
            (string)Data["playerFactionName"]!,
            status,
            kidnappedBy.TryGetValue(subjectId, out var captor) ? Faction(captor)?.Name : null,
            status is SubjectStatus.Dead or SubjectStatus.Kidnapped ? despawned : null,
            (bool?)pawn["mothballed"] == true,
            null,
            incapable,
            Relations(subjectId));
    }

    // Every relation the game would compute for the subject: the stored parents, and the siblings they imply.
    private static List<SubjectRelation> Relations(string subjectId)
    {
        var relations = new List<SubjectRelation>();
        foreach (var (otherId, _) in Data["pawns"]!.AsObject())
        {
            if (string.Equals(otherId, subjectId, StringComparison.Ordinal)) continue;
            if (RelationLabel(subjectId, otherId) is { } found) relations.Add(new SubjectRelation(otherId, found.Label, found.Def));
        }
        return relations;
    }

    // What other is to subject ("mother", "brother") with the relation's def name, or null.
    private static (string Label, string Def)? RelationLabel(string subjectId, string otherId)
    {
        if (Data["pawns"]![subjectId] is not { } subject || Data["pawns"]![otherId] is not { } other) return null;
        var otherGender = Gender((string?)other["gender"]);
        foreach (var relation in subject["directRelations"]!.AsArray())
        {
            if (string.Equals((string?)relation!["otherPawn"], otherId, StringComparison.Ordinal) && string.Equals((string?)relation["def"], "Parent", StringComparison.Ordinal))
                return (otherGender == PawnGender.Female ? "mother" : "father", "Parent");
        }
        foreach (var relation in other["directRelations"]!.AsArray())
        {
            if (string.Equals((string?)relation!["otherPawn"], subjectId, StringComparison.Ordinal) && string.Equals((string?)relation["def"], "Parent", StringComparison.Ordinal))
                return (otherGender == PawnGender.Female ? "daughter" : "son", "Child");
        }
        var mine = Parents(subject);
        var theirs = Parents(other);
        var shared = mine.Intersect(theirs, StringComparer.Ordinal).Count();
        if (shared == 0) return null;
        var full = shared >= 2 && mine.Count == theirs.Count;
        return ((full ? "" : "half-") + (otherGender == PawnGender.Female ? "sister" : "brother"), full ? "Sibling" : "HalfSibling");
    }

    private static HashSet<string> Parents(JsonNode pawn)
    {
        var parents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relation in pawn["directRelations"]!.AsArray())
        {
            if (string.Equals((string?)relation!["def"], "Parent", StringComparison.Ordinal)) _ = parents.Add((string)relation["otherPawn"]!);
        }
        foreach (var relation in pawn["virtualRelations"]!.AsArray())
        {
            if (string.Equals((string?)relation!["def"], "Parent", StringComparison.Ordinal)) _ = parents.Add((string)relation["record"]!);
        }
        return parents;
    }

    private static HashSet<string> DisabledWork(string subjectId)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        var raw = ReflectedNode.Parse(Xml(subjectId switch { Cheda => "Cheda", Lavexaga => "Lavexaga", Lavivon => "Lavivon", _ => throw new ArgumentException("not a fixture pawn", nameof(subjectId)) }));
        foreach (var slot in new[] { "childhood", "adulthood" })
        {
            if (raw.TextAt("story/" + slot) is { } backstory && Def("BackstoryDef", backstory)?["workDisables"] is JsonArray disables)
                foreach (var tag in disables) _ = tags.Add((string)tag!);
        }
        foreach (var trait in raw.Items("story/traits/allTraits"))
        {
            if (Def("TraitDef", trait.Text("def") ?? "") is not { } def) continue;
            var degree = trait.Whole("degree") ?? 0;
            var degreeData = def["degreeDatas"]?.AsArray().FirstOrDefault(d => Number(d!["degree"]) == degree);
            if (degreeData?["disabledWorkTags"] is JsonArray disabled) foreach (var tag in disabled) _ = tags.Add((string)tag!);
        }
        return tags;
    }

    private static JsonNode? Def(string type, string defName)
    {
        if (Data["defs"]![defName] is not JsonArray candidates) return null;
        return candidates.FirstOrDefault(c => string.Equals((string?)c!["_type"], type, StringComparison.Ordinal));
    }

    private static string FullName(JsonNode pawn)
    {
        var name = pawn["name"]!;
        if (name["name"] is { } single) return (string)single!;
        var first = (string)name["first"]!;
        var last = (string?)name["last"];
        var nick = (string?)name["nick"];
        return nick is null ? first + " " + last : first + " '" + nick + "' " + last;
    }

    private static string ShortName(string loadId, JsonNode pawn)
    {
        if (shortNames.TryGetValue(loadId, out var known)) return known;
        var name = pawn["name"]!;
        return (string?)name["name"] ?? (string?)name["nick"] ?? (string)name["first"]!;
    }

    // The miner keeps every def value as text, so numbers arrive as strings.
    private static int Number(JsonNode? node) => int.TryParse((string?)node, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static PawnGender Gender(string? gender) => gender switch { "Female" => PawnGender.Female, "None" => PawnGender.None, _ => PawnGender.Male };

    // The game's grammar placeholders as the fixture renders them: name and pronouns, sentences capitalised.
    private string Render(string text)
    {
        var name = Subject.ShortName;
        var gender = Subject.Gender;
        var rendered = text;
        foreach (var (key, value) in new[]
        {
            ("nameDef", name), ("nameFull", Subject.FullName), ("label", name), ("pronoun", Pronouns.Subject(gender)),
            ("possessive", Pronouns.Possessive(gender)), ("objective", Pronouns.Objective(gender)),
        })
        {
            rendered = rendered.Replace("[PAWN_" + key + "]", value, StringComparison.Ordinal).Replace("{PAWN_" + key + "}", value, StringComparison.Ordinal);
        }
        var sentences = rendered.Split(". ");
        return string.Join(". ", sentences.Select(Pronouns.Capitalize));
    }
}
