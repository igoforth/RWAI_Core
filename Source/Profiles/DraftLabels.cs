using AICore.Profiles;
using Verse;

namespace AICore;

// The origin draft's and the encounter line's words in the game's language, from the RWAI_Draft* and RWAI_Encounter*
// keys (KeyedText), built once per active language. A gendered frame is three keys, the base key with Male, Female
// and Other. English keeps its article rule; another language's frames carry their own, so its nouns go in bare.
public static class DraftLabels
{
    private static LoadedLanguage? language;
    private static DraftPhrases draft = DraftPhrases.English;
    private static EncounterPhrases encounter = EncounterPhrases.English;

    public static DraftPhrases Draft
    {
        get
        {
            Refresh();
            return draft;
        }
    }

    public static EncounterPhrases Encounter
    {
        get
        {
            Refresh();
            return encounter;
        }
    }

    public static TimePhrases Time => Draft.Time;

    private static void Refresh()
    {
        var active = LanguageDatabase.activeLanguage;
        if (active is null || ReferenceEquals(active, language)) return;
        var english = KeyedText.IsDefaultLanguage;
        draft = BuildDraft(english);
        encounter = BuildEncounter(english);
        language = active;
    }

    private static DraftPhrases BuildDraft(bool english)
    {
        var e = DraftPhrases.English;
        var t = TimePhrases.English;
        return new DraftPhrases
        {
            Article = english ? e.Article : DraftPhrases.Bare,
            Time = new TimePhrases
            {
                LessThanHour = Frame("RWAI_DraftTimeLessThanHour", t.LessThanHour),
                LessThanHourAgo = Frame("RWAI_DraftTimeLessThanHourAgo", t.LessThanHourAgo),
                Hour = Frame("RWAI_DraftTimeHour", t.Hour),
                Hours = Frame("RWAI_DraftTimeHours", t.Hours),
                Day = Frame("RWAI_DraftTimeDay", t.Day),
                Days = Frame("RWAI_DraftTimeDays", t.Days),
                Year = Frame("RWAI_DraftTimeYear", t.Year),
                Years = Frame("RWAI_DraftTimeYears", t.Years),
                Combined = Frame("RWAI_DraftTimeYearsAndDays", t.Combined),
                Ago = Frame("RWAI_DraftTimeAgo", t.Ago),
            },
            IdentityColonist = Gendered("RWAI_DraftIdentityColonist", e.IdentityColonist),
            IdentityMember = Gendered("RWAI_DraftIdentityMember", e.IdentityMember),
            Identity = Gendered("RWAI_DraftIdentity", e.Identity),
            ChildhoodJoined = Gendered("RWAI_DraftChildhoodJoined", e.ChildhoodJoined),
            Childhood = Gendered("RWAI_DraftChildhood", e.Childhood),
            Adulthood = Gendered("RWAI_DraftAdulthood", e.Adulthood),
            Family = Gendered("RWAI_DraftFamily", e.Family),
            FamilyByName = Gendered("RWAI_DraftFamilyByName", e.FamilyByName),
            Relative = Frame("RWAI_DraftRelative", e.Relative),
            Trait = Gendered("RWAI_DraftTrait", e.Trait),
            TraitBare = Gendered("RWAI_DraftTraitBare", e.TraitBare),
            Skills = Gendered("RWAI_DraftSkills", e.Skills),
            Skill = Frame("RWAI_DraftSkill", e.Skill),
            SkillMinor = Frame("RWAI_DraftSkillMinor", e.SkillMinor),
            SkillMajor = Frame("RWAI_DraftSkillMajor", e.SkillMajor),
            SkillDisabled = Frame("RWAI_DraftSkillDisabled", e.SkillDisabled),
            SkillMinorDisabled = Frame("RWAI_DraftSkillMinorDisabled", e.SkillMinorDisabled),
            SkillMajorDisabled = Frame("RWAI_DraftSkillMajorDisabled", e.SkillMajorDisabled),
            Incapable = Gendered("RWAI_DraftIncapable", e.Incapable),
            Belief = Gendered("RWAI_DraftBelief", e.Belief),
            BeliefMemes = Frame("RWAI_DraftBeliefMemes", e.BeliefMemes),
            Percent = Frame("RWAI_DraftPercent", e.Percent),
            ListSeparator = TextFrame.Separator(e.ListSeparator, KeyedText.Text("RWAI_CardComma")),
            Faction = Frame("RWAI_DraftFaction", e.Faction),
            FactionPlayer = Frame("RWAI_DraftFactionPlayer", e.FactionPlayer),
            StanceHostile = Frame("RWAI_DraftStanceHostile", e.StanceHostile),
            StanceAllied = Frame("RWAI_DraftStanceAllied", e.StanceAllied),
            StanceNeutral = Frame("RWAI_DraftStanceNeutral", e.StanceNeutral),
            StancePlayer = Frame("RWAI_DraftStancePlayer", e.StancePlayer),
            AnAnimal = Frame("RWAI_DraftAnAnimal", e.AnAnimal),
            PredicateAnimal = Frame("RWAI_DraftPredicateAnimal", e.PredicateAnimal),
            PredicateAnimalDead = Frame("RWAI_DraftPredicateAnimalDead", e.PredicateAnimalDead),
            PredicateColonyAnimal = Frame("RWAI_DraftPredicateColonyAnimal", e.PredicateColonyAnimal),
            PredicateColonyAnimalDead = Frame("RWAI_DraftPredicateColonyAnimalDead", e.PredicateColonyAnimalDead),
            PredicateKidnappedAlive = Frame("RWAI_DraftPredicateKidnappedAlive", e.PredicateKidnappedAlive),
            PredicateKidnappedDead = Frame("RWAI_DraftPredicateKidnappedDead", e.PredicateKidnappedDead),
            PredicateFellowColonistAlive = Frame("RWAI_DraftPredicateFellowColonistAlive", e.PredicateFellowColonistAlive),
            PredicateFellowColonistDead = Frame("RWAI_DraftPredicateFellowColonistDead", e.PredicateFellowColonistDead),
            PredicateColonistAlive = Frame("RWAI_DraftPredicateColonistAlive", e.PredicateColonistAlive),
            PredicateColonistDead = Frame("RWAI_DraftPredicateColonistDead", e.PredicateColonistDead),
            PredicateLivesElsewhere = Frame("RWAI_DraftPredicateLivesElsewhere", e.PredicateLivesElsewhere),
            PredicateLivesElsewhereMember = Frame("RWAI_DraftPredicateLivesElsewhereMember", e.PredicateLivesElsewhereMember),
            PredicateWhereaboutsUnknown = Frame("RWAI_DraftPredicateWhereaboutsUnknown", e.PredicateWhereaboutsUnknown),
            PredicateAliveMember = Frame("RWAI_DraftPredicateAliveMember", e.PredicateAliveMember),
            PredicateDeadMember = Frame("RWAI_DraftPredicateDeadMember", e.PredicateDeadMember),
            PredicateAlive = Frame("RWAI_DraftPredicateAlive", e.PredicateAlive),
            PredicateDead = Frame("RWAI_DraftPredicateDead", e.PredicateDead),
        };
    }

    private static EncounterPhrases BuildEncounter(bool english)
    {
        var e = EncounterPhrases.English;
        return new EncounterPhrases
        {
            Article = english ? e.Article : DraftPhrases.Bare,
            ListSeparator = TextFrame.Separator(e.ListSeparator, KeyedText.Text("RWAI_CardComma")),
            Line = Frame("RWAI_EncounterLine", e.Line),
            LineWithLetter = Frame("RWAI_EncounterLineWithLetter", e.LineWithLetter),
            LetterTitled = Frame("RWAI_EncounterLetterTitled", e.LetterTitled),
            Home = Frame("RWAI_EncounterHome", e.Home),
            Settlement = Frame("RWAI_EncounterSettlement", e.Settlement),
            Site = Frame("RWAI_EncounterSite", e.Site),
            Camp = Frame("RWAI_EncounterCamp", e.Camp),
            TemporaryMap = Frame("RWAI_EncounterTemporaryMap", e.TemporaryMap),
            Space = Frame("RWAI_EncounterSpace", e.Space),
            PocketMap = Frame("RWAI_EncounterPocketMap", e.PocketMap),
            Map = Frame("RWAI_EncounterMap", e.Map),
            Caravan = Frame("RWAI_EncounterCaravan", e.Caravan),
            World = Frame("RWAI_EncounterWorld", e.World),
            PlaceLabel = Frame("RWAI_EncounterPlaceLabel", e.PlaceLabel),
            PlaceFaction = Frame("RWAI_EncounterPlaceFaction", e.PlaceFaction),
            PlaceBiome = Frame("RWAI_EncounterPlaceBiome", e.PlaceBiome),
            Founder = Frame("RWAI_EncounterFounder", e.Founder),
            FounderScenario = Frame("RWAI_EncounterFounderScenario", e.FounderScenario),
            AnIncident = Frame("RWAI_EncounterAnIncident", e.AnIncident),
            IncidentBy = Frame("RWAI_EncounterIncidentBy", e.IncidentBy),
            IncidentDetails = Frame("RWAI_EncounterIncidentDetails", e.IncidentDetails),
            Quest = Frame("RWAI_EncounterQuest", e.Quest),
            QuestOf = Frame("RWAI_EncounterQuestOf", e.QuestOf),
            Met = Frame("RWAI_EncounterMet", e.Met),
            Made = Frame("RWAI_EncounterMade", e.Made),
            AsKindOf = Frame("RWAI_EncounterAsKindOf", e.AsKindOf),
            AsKind = Frame("RWAI_EncounterAsKind", e.AsKind),
            AsStrangerOf = Frame("RWAI_EncounterAsStrangerOf", e.AsStrangerOf),
            AsStranger = Frame("RWAI_EncounterAsStranger", e.AsStranger),
        };
    }

    private static string Frame(string key, string english) => KeyedText.Frame(key, english);

    private static Gendered Gendered(string key, Gendered english) =>
        new(Frame(key + "Male", english.Male), Frame(key + "Female", english.Female), Frame(key + "Other", english.Other));
}
