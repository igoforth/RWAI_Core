using System.Globalization;
using AICore.Profiles;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AICore.Profiles;

// The profile resolver over the live game, built for one subject on the game thread and used there: it indexes
// every pawn the world knows by its load id and the corpses on the maps, and answers the clean pass's questions
// from the defs, the faction and ideo managers, the battle log and the subject's own trackers. Nothing here keeps
// a game object past the reflection.
public sealed class GameProfileResolver : IProfileResolver
{
    private readonly Pawn subject;
    private readonly Dictionary<string, Pawn> pawnsById = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Corpse> corpsesById = [];
    private readonly Dictionary<string, Pawn> captors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResolvedPawn> resolved = new(StringComparer.Ordinal);
    private IReadOnlyList<ResolvedRecordDef>? recordDefs;

    public GameProfileResolver(Pawn subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        this.subject = subject;
        foreach (var pawn in PawnsFinder.All_AliveOrDead) pawnsById[LoadId(pawn)] = pawn;
        foreach (var map in Find.Maps)
        {
            foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
            {
                if (thing is Corpse corpse && corpse.InnerPawn is { } inner)
                {
                    corpsesById[corpse.thingIDNumber] = corpse;
                    pawnsById[LoadId(inner)] = inner;
                }
            }
        }
        foreach (var faction in Find.FactionManager.AllFactionsListForReading)
        {
            foreach (var kidnapped in faction.kidnapped?.KidnappedPawnsListForReading ?? [])
                captors[LoadId(kidnapped)] = kidnapped;
        }
        Subject = BuildSubject();
    }

    public ProfileSubject Subject { get; }

    public IReadOnlyList<ResolvedRecordDef> RecordDefs => recordDefs ??=
        [.. DefDatabase<RecordDef>.AllDefsListForReading.Select(r => new ResolvedRecordDef(r.defName, r.label, r.type == RecordType.Time))];

    public static string LoadId(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return "Thing_" + pawn.ThingID;
    }

    public ResolvedPawn? Pawn(string loadId)
    {
        if (resolved.TryGetValue(loadId, out var known)) return known;
        if (!pawnsById.TryGetValue(loadId, out var pawn)) return null;
        var humanlike = pawn.RaceProps.Humanlike;
        var faction = pawn.Faction is { } owner ? Describe(owner) : null;
        var relation = pawn == subject ? null : subject.GetMostImportantRelation(pawn)?.GetGenderSpecificLabel(pawn);
        var withColony = WithColony(pawn);
        var result = new ResolvedPawn(
            loadId,
            pawn.Name?.ToStringFull ?? pawn.LabelCap,
            pawn.LabelShort,
            Gender(pawn.gender),
            humanlike,
            humanlike ? null : pawn.def.label,
            pawn.Dead,
            humanlike && faction?.Stance == FactionStance.Player && (withColony || pawn.Dead),
            !humanlike && faction?.Stance == FactionStance.Player && (withColony || pawn.Dead),
            pawn.IsWorldPawn() && !withColony,
            faction,
            Captor(pawn)?.Name,
            relation);
        resolved[loadId] = result;
        return result;
    }

    public ResolvedPawn? CorpseOf(int thingIdNumber) =>
        corpsesById.TryGetValue(thingIdNumber, out var corpse) && corpse.InnerPawn is { } inner ? Pawn(LoadId(inner)) : null;

    public ResolvedPawn? Attacker(string logEntryId)
    {
        foreach (var entry in Find.BattleLog.Battles.SelectMany(b => b.Entries))
        {
            if (!string.Equals(entry.GetUniqueLoadID(), logEntryId, StringComparison.Ordinal)) continue;
            var initiator = entry switch
            {
                BattleLogEntry_MeleeCombat melee => melee.initiator,
                BattleLogEntry_RangedImpact impact => impact.initiatorPawn,
                BattleLogEntry_RangedFire fire => fire.initiatorPawn,
                BattleLogEntry_ExplosionImpact explosion => explosion.initiatorPawn,
                _ => null,
            };
            return initiator is null ? null : Pawn(LoadId(initiator));
        }
        return null;
    }

    public ResolvedFaction? Faction(string loadId)
    {
        foreach (var faction in Find.FactionManager.AllFactionsListForReading)
        {
            if (string.Equals(faction.GetUniqueLoadID(), loadId, StringComparison.Ordinal)) return Describe(faction);
        }
        return null;
    }

    public ResolvedIdeo? Ideo(string loadId)
    {
        foreach (var ideo in Find.IdeoManager.IdeosListForReading)
        {
            if (string.Equals(ideo.GetUniqueLoadID(), loadId, StringComparison.Ordinal))
                return new ResolvedIdeo(ideo.name, [.. ideo.memes.Select(m => m.label)]);
        }
        return null;
    }

    public string? Precept(string loadId)
    {
        foreach (var ideo in Find.IdeoManager.IdeosListForReading)
        {
            foreach (var precept in ideo.PreceptsListForReading)
            {
                if (string.Equals(precept.GetUniqueLoadID(), loadId, StringComparison.Ordinal))
                    return precept.def.issue is { } issue ? issue.label + ": " + precept.def.label : precept.def.label;
            }
        }
        return null;
    }

    public ResolvedRecord? RelationshipRecord(string loadId)
    {
        ArgumentNullException.ThrowIfNull(loadId);
        const string prefix = "RelationshipRecord_";
        if (!loadId.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(loadId[prefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) return null;
        try
        {
            var record = Find.RelationshipRecords.GetRecord(id);
            return new ResolvedRecord(record.Name, Gender(record.Gender));
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    public string? Label(DefKind kind, string defName) => kind switch
    {
        DefKind.Need => DefDatabase<NeedDef>.GetNamedSilentFail(defName)?.label,
        DefKind.Job => DefDatabase<JobDef>.GetNamedSilentFail(defName)?.reportString,
        DefKind.Gene => DefDatabase<GeneDef>.GetNamedSilentFail(defName)?.label,
        DefKind.Xenotype => DefDatabase<XenotypeDef>.GetNamedSilentFail(defName)?.label,
        DefKind.Color => DefDatabase<ColorDef>.GetNamedSilentFail(defName)?.label,
        DefKind.Beard => DefDatabase<BeardDef>.GetNamedSilentFail(defName)?.label,
        DefKind.Tattoo => DefDatabase<TattooDef>.GetNamedSilentFail(defName)?.label,
        DefKind.PawnKind => DefDatabase<PawnKindDef>.GetNamedSilentFail(defName)?.label,
        DefKind.MentalState => DefDatabase<MentalStateDef>.GetNamedSilentFail(defName)?.label,
        DefKind.Inspiration => DefDatabase<InspirationDef>.GetNamedSilentFail(defName)?.label,
        DefKind.Title => DefDatabase<RoyalTitleDef>.GetNamedSilentFail(defName)?.GetLabelFor(subject),
        _ => null,
    };

    public string? Relation(string defName, PawnGender otherGender)
    {
        var def = DefDatabase<PawnRelationDef>.GetNamedSilentFail(defName);
        if (def is null) return null;
        return otherGender == PawnGender.Female && !def.labelFemale.NullOrEmpty() ? def.labelFemale : def.label;
    }

    public ResolvedBackstory? Backstory(string defName)
    {
        var def = DefDatabase<BackstoryDef>.GetNamedSilentFail(defName);
        return def is null ? null : new ResolvedBackstory(def.TitleFor(subject.gender), Render(def.description));
    }

    public ResolvedTrait? Trait(string defName, int degree)
    {
        var data = DefDatabase<TraitDef>.GetNamedSilentFail(defName)?.DataAtDegree(degree);
        return data is null ? null : new ResolvedTrait(data.GetLabelFor(subject), Render(data.description));
    }

    public ResolvedHediff? Hediff(string defName, double severity)
    {
        var def = DefDatabase<HediffDef>.GetNamedSilentFail(defName);
        if (def is null) return null;
        var stage = def.stages is { Count: > 0 } stages ? stages[def.StageAtSeverity((float)severity)].label : null;
        return new ResolvedHediff(def.label, string.IsNullOrEmpty(stage) ? null : stage, def.chronic);
    }

    public string? BodyPart(string bodyDef, int index)
    {
        var parts = DefDatabase<BodyDef>.GetNamedSilentFail(bodyDef)?.AllParts;
        return parts is not null && index >= 0 && index < parts.Count ? parts[index].Label : null;
    }

    public ResolvedThought? Thought(string defName)
    {
        var stage = DefDatabase<ThoughtDef>.GetNamedSilentFail(defName)?.stages is { Count: > 0 } stages ? stages[0] : null;
        return stage is null ? null : new ResolvedThought(stage.label.StripTags(), stage.description?.StripTags(), stage.baseMoodEffect);
    }

    public ResolvedSkill? Skill(string defName)
    {
        var def = DefDatabase<SkillDef>.GetNamedSilentFail(defName);
        return def is null ? null : new ResolvedSkill(def.skillLabel, (def.disablingWorkTags & subject.CombinedDisabledWorkTags) != WorkTags.None);
    }

    public ResolvedItem? Item(string defName, string? stuffDef)
    {
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
        if (def is null) return null;
        var stuff = stuffDef is null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(stuffDef);
        return new ResolvedItem(GenLabel.ThingLabel(def, stuff).StripTags(), (int)Math.Round(def.GetStatValueAbstract(StatDefOf.MaxHitPoints, stuff)));
    }

    public ResolvedGene? Gene(string defName)
    {
        var def = DefDatabase<GeneDef>.GetNamedSilentFail(defName);
        return def is null ? null : new ResolvedGene(def.label, def.displayCategory?.defName.StartsWith("Cosmetic", StringComparison.Ordinal) == true);
    }

    private ProfileSubject BuildSubject()
    {
        var gameTick = (long)Find.TickManager.TicksGame;
        var captor = Captor(subject);
        var status = subject.Dead ? SubjectStatus.Dead
            : captor is not null ? SubjectStatus.Kidnapped
            : subject.IsPrisonerOfColony ? SubjectStatus.Prisoner
            : subject.IsSlaveOfColony ? SubjectStatus.Slave
            : subject.HostFaction is { } host && host.IsPlayer ? SubjectStatus.Guest
            : subject.Faction is { IsPlayer: true } ? SubjectStatus.Colonist
            : SubjectStatus.Stranger;
        // the corpse keeps the time of death; a pawn whose corpse is gone (or who was carried off) last left a map at its despawn tick
        long? statusTick = status switch
        {
            SubjectStatus.Dead => subject.Corpse?.timeOfDeath is > 0 and var death ? death : subject.despawnedTick is >= 0 and var despawned ? despawned : null,
            SubjectStatus.Kidnapped => subject.despawnedTick is >= 0 and var left ? left : null,
            _ => null,
        };
        var relations = new List<SubjectRelation>();
        foreach (var other in subject.relations?.RelatedPawns ?? [])
        {
            if (other == subject || subject.GetMostImportantRelation(other) is not { } def) continue;
            relations.Add(new SubjectRelation(LoadId(other), def.GetGenderSpecificLabel(other), def.defName));
        }
        return new ProfileSubject(
            LoadId(subject),
            subject.Name?.ToStringFull ?? subject.LabelCap,
            subject.LabelShort,
            Gender(subject.gender),
            gameTick,
            GenTicks.TicksAbs,
            RimWorld.Faction.OfPlayer.Name,
            status,
            captor?.Name,
            statusTick,
            Find.WorldPawns.pawnsMothballed.Contains(subject),
            null,
            [.. subject.CombinedDisabledWorkTags.GetAllSelectedItems<WorkTags>().Where(t => t != WorkTags.None).Select(t => t.LabelTranslated())],
            relations);
    }

    // Where the colony is: a player home map (spawned or held, as in a bed or a casket), a player caravan, or a
    // transport pod the player sent. A world pawn of the player's faction (a relative generated with a colonist and
    // never met, a starting pawn left out) is none of these.
    private static bool WithColony(Pawn pawn) =>
        pawn.MapHeld is { IsPlayerHome: true }
        || pawn.IsPlayerControlledCaravanMember()
        || (pawn.Faction is { IsPlayer: true } && PawnUtility.IsTravelingInTransportPodWorldObject(pawn));

    private RimWorld.Faction? Captor(Pawn pawn)
    {
        if (!captors.ContainsKey(LoadId(pawn))) return null;
        foreach (var faction in Find.FactionManager.AllFactionsListForReading)
        {
            if (faction.kidnapped?.KidnappedPawnsListForReading.Contains(pawn) == true) return faction;
        }
        return null;
    }

    private static ResolvedFaction Describe(RimWorld.Faction faction) => new(
        faction.Name,
        faction.def.label,
        faction.IsPlayer ? FactionStance.Player : faction.PlayerRelationKind switch
        {
            FactionRelationKind.Hostile => FactionStance.Hostile,
            FactionRelationKind.Ally => FactionStance.Ally,
            _ => FactionStance.Neutral,
        });

    // The game's own rendering of backstory and trait prose for the subject: name and pronouns substituted,
    // sentences adjusted, as BackstoryDef.FullDescriptionFor renders its first paragraph.
    private string Render(string? template) => string.IsNullOrEmpty(template) ? "" : template.Formatted(subject.Named("PAWN")).AdjustedFor(subject).Resolve().StripTags();

    private static PawnGender Gender(Verse.Gender gender) => gender switch
    {
        Verse.Gender.Male => PawnGender.Male,
        Verse.Gender.Female => PawnGender.Female,
        _ => PawnGender.None,
    };
}
