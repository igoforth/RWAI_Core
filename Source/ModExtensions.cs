using Verse;

namespace AICore;

// What a def tells RimWorldAI about the events it makes, for a mod author who knows better than the default rule:
//   <modExtensions><li Class="AICore.RWAIEventExtension"><severity>5</severity><remark>false</remark></li></modExtensions>
// severity is the event's 0 to 10 (0: not recorded); left at -1 the def takes the default of its kind. Read on
// InteractionDef today (EventSeverity.Interaction); the same extension on another kind of def is the place to declare
// that kind's severity once its hook reads it.
// remark says whether colonists who saw or heard the event say something about it (CONVERSATION.md 26): false never,
// true even below the severity floor, left out the default rule. Read on the def that made the event: IncidentDef,
// LetterDef, MessageTypeDef, ThoughtDef, InteractionDef, MentalStateDef and TaleDef.
public sealed class RWAIEventExtension : DefModExtension
{
    public int severity = -1;

    public bool? remark;

    public int? Declared => severity < 0 ? null : Math.Min(severity, Perception.EventSeverity.Max);

    public override IEnumerable<string> ConfigErrors()
    {
        if (severity > Perception.EventSeverity.Max) yield return $"RWAIEventExtension severity {severity} is above {Perception.EventSeverity.Max}";
    }
}

// Whether pawns of a race get a RimWorldAI profile (origin, persona, saga, the Profile tab and memories):
//   <modExtensions><li Class="AICore.RWAIProfileExtension"><profiles>false</profiles></li></modExtensions>
// on the race's ThingDef. Every humanlike race gets one by default, flesh or not (androids, synths); a race of
// humanlikes that are not people (a mod's drones or golems) turns it off, and a non-humanlike race that should be
// treated as a person turns it on.
public sealed class RWAIProfileExtension : DefModExtension
{
    public bool profiles = true;
}
