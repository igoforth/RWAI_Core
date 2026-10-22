using AICore.Ledger;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace AICore.Perception;

// The event hooks. Each is a postfix that runs on the game thread, reads what it needs from the game, builds one
// envelope and hands it to the EventFeed, which only enqueues. Severity comes from EventSeverity; the subject string
// is what the throttle treats as "the same event again". The hooks around work that sends its own letters
// (Kill, MakeDowned, TryStartMentalState, StartSocialFight, TryExecute) open an Event scope in a prefix and close it in a finalizer, so
// those letters, messages and tales fold into the hook's event (see CaptureScope).

// Every letter (LetterStack.ReceiveLetter) and every historical message (Messages.Message) is archived through this
// one method, along with dialogs some incidents and quests archive; Add returns false for one already archived.
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(Archive), nameof(Archive.Add))]
public static class Archive_Add_Patch
{
    public static void Postfix(IArchivable archivable, bool __result)
    {
        if (!__result || archivable is null) return;
        Capture.Run("Archive.Add", () =>
        {
            var tick = Capture.Tick;
            switch (archivable)
            {
                case Letter letter:
                    if (!letter.CanShowInLetterStack) return;
                    AICoreMod.Profiles?.Encounters.Letter(archivable.ArchivedLabel, archivable.ArchivedTooltip);
                    Record(tick, EventSeverity.Letter(letter.def?.defName, Capture.Urgency(letter.def)), letter.def?.defName ?? nameof(Letter), archivable, letter.relatedFaction?.Name, letter.lookTargets,
                        EventPlaces.ForLetter(Capture.Urgency(letter.def)));
                    break;
                case Message message:
                    var text = Capture.Clip(message.text) ?? "";
                    var envelope = new EventEnvelope(tick, EventSeverity.Message(message.def?.defName), new EventPayload.Message(message.def?.defName ?? "", text), Capture.LookPawns(message.lookTargets));
                    _ = AICoreMod.Events!.Record(Placed(envelope, message.lookTargets, EventPlaces.ForMessage(message.def?.defName)), text);
                    break;
                case ArchivedDialog dialog:
                    Record(tick, EventSeverity.Letter(null), nameof(ArchivedDialog), archivable, dialog.relatedFaction?.Name, archivable.LookTargets, PerceptionKind.Quiet);
                    break;
                default:
                    Record(tick, EventSeverity.LetterDefault, archivable.GetType().Name, archivable, null, archivable.LookTargets, PerceptionKind.Quiet);
                    break;
            }
        });
    }

    private static void Record(long tick, int severity, string def, IArchivable archivable, string? faction, LookTargets? targets, PerceptionKind reach)
    {
        var label = Capture.Clip(archivable.ArchivedLabel) ?? def;
        var payload = new EventPayload.Letter(def, label, Capture.Clip(archivable.ArchivedTooltip), faction);
        _ = AICoreMod.Events!.Record(Placed(new EventEnvelope(tick, severity, payload, Capture.LookPawns(targets)), targets, reach), label);
    }

    // Where the look targets point, with whoever perceived it there (Capture.Placed).
    private static EventEnvelope Placed(EventEnvelope envelope, LookTargets? targets, PerceptionKind reach) =>
        Capture.Where(targets) is { } where ? Capture.Placed(envelope, where.Map, where.Cell, reach) : envelope;
}

// Alert_Critical.AlertActiveUpdate sends "Critical alert: ..." as a ThreatBig message the frame an alert turns on.
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(Alert_Critical), nameof(Alert_Critical.AlertActiveUpdate))]
public static class Alert_Critical_AlertActiveUpdate_Patch
{
    public static void Prefix(out bool __state) => __state = Capture.Enter(CaptureScope.CriticalAlert);

    public static void Finalizer(bool __state) => Capture.Exit(CaptureScope.CriticalAlert, __state);
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct KillState(bool Entered, PawnStanding? Standing, Map? Map, IntVec3 Cell);

// The postfix runs after the pawn is despawned and its corpse placed, so who the pawn was to the colony and whether
// the game itself treats the death as news (PawnUtility.ShouldSendNotificationAbout, false for world pawns, pawns being
// generated and subhumans) are read in the prefix, as Kill reads them before its side effects.
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
public static class Pawn_Kill_Patch
{
    public static void Prefix(Pawn __instance, DamageInfo? dinfo, out KillState __state)
    {
        __state = default;
        if (__instance is null || __instance.Dead || !Capture.Enter(CaptureScope.Event)) return;
        PawnStanding? standing = null;
        try
        {
            // ShouldSendNotificationAbout is false for every pawn of another faction, so a raider or a visitor dying on
            // the map is kept by the second test: the colony saw it happen, and a colonist may have done it
            var read = Capture.Standing(__instance);
            var colonyKiller = dinfo?.Instigator is Pawn killer && Capture.OfColony(Capture.Standing(killer));
            if (PawnUtility.ShouldSendNotificationAbout(__instance) || Capture.OfColony(read)
                || (__instance.MapHeld is not null && (__instance.RaceProps.Humanlike || colonyKiller)))
                standing = read;
        }
        catch (Exception ex)
        {
            AICoreMod.Events?.Fault("Pawn.Kill", ex);
        }
        __state = new KillState(true, standing, __instance.MapHeld, __instance.PositionHeld);
    }

    public static void Postfix(Pawn __instance, DamageInfo? dinfo, Hediff exactCulprit, KillState __state)
    {
        if (__state.Standing is not { } standing || __instance is not { Dead: true }) return;
        Capture.Run("Pawn.Kill", () =>
        {
            var killer = dinfo?.Instigator as Pawn;
            var severity = EventSeverity.Death(standing, killer?.Faction == Faction.OfPlayer);
            if (severity == 0) return;
            var cause = exactCulprit?.def?.label ?? dinfo?.Def?.label;
            List<EventPawn> pawns = [new(__instance.thingIDNumber, PawnRole.Victim)];
            if (killer is not null && killer != __instance) pawns.Add(new EventPawn(killer.thingIDNumber, PawnRole.Doer));
            Witnesses.Add(pawns, __state.Map, __state.Cell, Violent(dinfo, __instance) ? PerceptionKind.Violence : PerceptionKind.Quiet);
            var payload = new EventPayload.Death(Capture.Ref(__instance), __instance.KindLabel, cause, Capture.RefOrNull(killer));
            _ = AICoreMod.Events!.Record(new EventEnvelope(Capture.Tick, severity, payload, pawns) { Place = Capture.PlaceOf(__state.Map, __state.Cell) }, __instance.ThingID);
        });
    }

    public static void Finalizer(KillState __state) => Capture.Exit(CaptureScope.Event, __state.Entered);

    // The game's own test for damage that makes a noise (GenClamor Harm in Pawn_HealthTracker.PreApplyDamage).
    internal static bool Violent(DamageInfo? dinfo, Pawn pawn) => dinfo is { Def: { } def } && def.ExternalViolenceFor(pawn);
}

// MakeDowned is private and the one place every downing goes through (Pawn.Notify_Downed is virtual and only
// forwards to comps).
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.MakeDowned))]
public static class Pawn_HealthTracker_MakeDowned_Patch
{
    public static void Prefix(out bool __state) => __state = Capture.Enter(CaptureScope.Event);

    public static void Postfix(Pawn ___pawn, DamageInfo? dinfo, Hediff hediff)
    {
        if (___pawn is not { Downed: true, Dead: false }) return;
        Capture.Run("Pawn_HealthTracker.MakeDowned", () =>
        {
            if (!Capture.Present(___pawn)) return;
            var severity = EventSeverity.Downed(Capture.Standing(___pawn));
            if (severity == 0) return;
            var attacker = dinfo?.Instigator as Pawn;
            var cause = dinfo?.Def?.label ?? hediff?.def?.label;
            List<EventPawn> pawns = [new(___pawn.thingIDNumber, PawnRole.Victim)];
            if (attacker is not null && attacker != ___pawn) pawns.Add(new EventPawn(attacker.thingIDNumber, PawnRole.Doer));
            if (___pawn.Spawned) Witnesses.Add(pawns, ___pawn.Map, ___pawn.Position, Pawn_Kill_Patch.Violent(dinfo, ___pawn) ? PerceptionKind.Violence : PerceptionKind.Quiet);
            var payload = new EventPayload.Downed(Capture.Ref(___pawn), ___pawn.KindLabel, cause, Capture.RefOrNull(attacker));
            var place = ___pawn.Spawned ? Capture.PlaceOf(___pawn.Map, ___pawn.Position) : null;
            _ = AICoreMod.Events!.Record(new EventEnvelope(Capture.Tick, severity, payload, pawns) { Place = place }, ___pawn.ThingID);
        });
    }

    public static void Finalizer(bool __state) => Capture.Exit(CaptureScope.Event, __state);
}

// A pawn picked up by a carrier not of the colony (EventSeverity.CarriedOff): the moment a kidnapping can be seen, since
// the game's tale and letter come only once the carrier leaves the map. The carry is watched, not the job, so a modded
// kidnap job counts too. Both overloads: the haul toil's (Thing, int, bool) and the plain one. Pawns are never split, so
// the carried thing is the item itself.
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch]
public static class Pawn_CarryTracker_TryStartCarry_Patch
{
    public static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
    [
        AccessTools.Method(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry), [typeof(Thing)]),
        AccessTools.Method(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry), [typeof(Thing), typeof(int), typeof(bool)]),
    ];

    public static void Postfix(Pawn_CarryTracker __instance, Thing item)
    {
        if (item is not Pawn carried || __instance?.pawn is not { Spawned: true } carrier || !ReferenceEquals(__instance.CarriedThing, carried)) return;
        Capture.Run("Pawn_CarryTracker.TryStartCarry", () =>
        {
            if (!carried.RaceProps.Humanlike || carried.Dead) return;
            var player = Faction.OfPlayer;
            var hostile = carrier.HostileTo(player);
            var severity = EventSeverity.CarriedOff(Capture.Standing(carried), carried.Downed, carrier.Faction == player, hostile, carrier.Faction == carried.Faction);
            if (severity == 0) return;
            List<EventPawn> pawns = [new(carried.thingIDNumber, PawnRole.Victim), new(carrier.thingIDNumber, PawnRole.Doer)];
            Witnesses.Add(pawns, carrier.Map, carrier.Position, EventPlaces.ForCarriedOff(hostile));
            var payload = new EventPayload.CarriedOff(Capture.Ref(carried), carried.KindLabel, Capture.Ref(carrier), carrier.Faction?.Name);
            var envelope = new EventEnvelope(Capture.Tick, severity, payload, pawns) { Place = Capture.PlaceOf(carrier.Map, carrier.Position) };
            _ = AICoreMod.Events!.Record(envelope, carried.ThingID);
        });
    }
}

[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(MentalStateHandler), nameof(MentalStateHandler.TryStartMentalState))]
public static class MentalStateHandler_TryStartMentalState_Patch
{
    public static void Prefix(out bool __state) => __state = Capture.Enter(CaptureScope.Event);

    public static void Postfix(bool __result, Pawn ___pawn, MentalStateDef stateDef, string reason, Pawn otherPawn, bool transitionSilently)
    {
        if (!__result || transitionSilently || ___pawn is null || stateDef is null) return;
        Capture.Run("MentalStateHandler.TryStartMentalState", () =>
        {
            var standing = Capture.Standing(___pawn);
            // outside the colony, only what the game announces with a letter: a raider's PanicFlee
            // (MentalStateHandler.Notify_DamageTaken) has none and would add a row per fleeing raider
            if (!Capture.OfColony(standing) && (stateDef.beginLetter.NullOrEmpty() || !PawnUtility.ShouldSendNotificationAbout(___pawn))) return;
            var severity = EventSeverity.MentalState(stateDef.defName, Capture.Intensity(stateDef), stateDef.IsAggro, standing);
            List<EventPawn> pawns = [new(___pawn.thingIDNumber, PawnRole.Subject)];
            if (otherPawn is not null && otherPawn != ___pawn) pawns.Add(new EventPawn(otherPawn.thingIDNumber, PawnRole.Victim));
            if (___pawn.Spawned) Witnesses.Add(pawns, ___pawn.Map, ___pawn.Position, stateDef.IsAggro ? PerceptionKind.Violence : PerceptionKind.Quiet);
            var payload = new EventPayload.MentalState(Capture.Ref(___pawn), stateDef.defName, stateDef.label ?? stateDef.defName, Capture.Clip(reason), Capture.RefOrNull(otherPawn));
            var place = ___pawn.Spawned ? Capture.PlaceOf(___pawn.Map, ___pawn.Position) : null;
            _ = AICoreMod.Events!.Record(new EventEnvelope(Capture.Tick, severity, payload, pawns) { Place = place }, Subject(stateDef, ___pawn, otherPawn));
        });
    }

    public static void Finalizer(bool __state) => Capture.Exit(CaptureScope.Event, __state);

    // A social fight starts the state on both fighters (Pawn_InteractionsTracker.StartSocialFight), so it is keyed by
    // the pair and the second start is a repeat; a pack of animals turning manhunter at once is one event.
    private static string Subject(MentalStateDef stateDef, Pawn pawn, Pawn? other)
    {
        if (other is not null && string.Equals(stateDef.defName, "SocialFighting", StringComparison.Ordinal))
        {
            var (low, high) = pawn.thingIDNumber < other.thingIDNumber ? (pawn, other) : (other, pawn);
            return $"{stateDef.defName}:{low.ThingID}:{high.ThingID}";
        }
        return stateDef.defName + ":" + (pawn.RaceProps.Humanlike ? pawn.ThingID : "animals");
    }
}

// StartSocialFight sends its message and records the SocialFight tale around the two TryStartMentalState calls; the
// scope folds both into the fight's MentalState event.
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.StartSocialFight))]
public static class Pawn_InteractionsTracker_StartSocialFight_Patch
{
    public static void Prefix(out bool __state) => __state = Capture.Enter(CaptureScope.Event);

    public static void Finalizer(bool __state) => Capture.Exit(CaptureScope.Event, __state);
}

[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
public static class IncidentWorker_TryExecute_Patch
{
    public static void Prefix(out bool __state) => __state = Capture.Enter(CaptureScope.Event);

    public static void Postfix(IncidentWorker __instance, IncidentParms parms, bool __result)
    {
        if (!__result || __instance?.def is not { } def || parms is null) return;
        Capture.Run("IncidentWorker.TryExecute", () =>
        {
            var events = AICoreMod.Events!;
            var (letter, letterPlace) = events.TakeFolded();
            // TryExecute answers true without running the worker when the incident needs colonists and the map has none
            if (parms.target is Map map && def.requireColonistsPresent && map.mapPawns.FreeColonistsSpawnedCount == 0) return;
            var category = def.category?.defName;
            var points = parms.points >= 0 ? (int)Math.Round(parms.points) : -1;
            var payload = new EventPayload.Incident(def.defName, def.label ?? def.defName, category ?? "", parms.faction?.Name, points, letter?.Label, letter?.Text);
            var envelope = new EventEnvelope(Capture.Tick, EventSeverity.Incident(category), payload);
            // where it happened: among what it spawned (raiders, pods, travellers), else where its letter pointed, else
            // the spawn centre the storyteller chose
            var place = events.SpawnedPlace() ?? letterPlace ?? (parms.target is Map target ? Capture.PlaceOf(target, parms.spawnCenter) : null);
            if (place is { } at && Find.Maps.Find(m => m.uniqueID == at.Map) is { } placeMap)
                envelope = Capture.Placed(envelope, placeMap, new IntVec3(at.X, 0, at.Z), EventPlaces.ForIncident(category));
            _ = events.Record(envelope, def.defName);
        });
    }

    public static void Finalizer(bool __state) => Capture.Exit(CaptureScope.Event, __state);
}

// Inside an Event scope (an incident's TryExecute above all), what the game spawns says where the event happened: a
// raid's pawns and pods, a trader's caravan, a cargo pod, a ship chunk. Every spawn passes here (the shorter overloads
// forward to this one), so the postfix asks the feed's one flag before it reads anything.
[PatchFeature("RWAI_FeatureEventPlaces")]
[HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.Spawn), [typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4), typeof(WipeMode), typeof(bool), typeof(bool)])]
public static class GenSpawn_Spawn_Patch
{
    public static void Postfix(Thing __result, Map map, bool respawningAfterLoad)
    {
        if (AICoreMod.Events is not { Scoped: true } events || __result is null || map is null || respawningAfterLoad) return;
        if (__result is not (Pawn or Skyfaller) && __result.def?.category is not (ThingCategory.Building or ThingCategory.Item)) return;
        Capture.Run("GenSpawn.Spawn", () =>
        {
            if (Capture.PlaceOf(map, __result.Position) is { } place) events.Spawned(place, __result is Pawn);
        });
    }
}

[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(TaleRecorder), nameof(TaleRecorder.RecordTale))]
public static class TaleRecorder_RecordTale_Patch
{
    public static void Postfix(TaleDef def, object[] args, Tale __result)
    {
        if (__result is null || def is null) return;
        var severity = EventSeverity.Tale(def.defName, def.baseInterest);
        if (severity == 0) return;
        Capture.Run("TaleRecorder.RecordTale", () =>
        {
            var pawns = new List<EventPawn>();
            var refs = new List<PawnRef>();
            Pawn? placed = null;
            foreach (var pawn in (args ?? []).OfType<Pawn>())
            {
                if (refs.Exists(r => r.Id == pawn.thingIDNumber)) continue;
                pawns.Add(new EventPawn(pawn.thingIDNumber, PawnRole.Subject));
                refs.Add(Capture.Ref(pawn));
                if (placed is null && pawn.Spawned) placed = pawn;
            }
            List<string> symbols = [.. new[] { def.firstPawnSymbol, def.secondPawnSymbol }.Take(refs.Count).Where(s => !s.NullOrEmpty())];
            var payload = new EventPayload.Tale(def.defName, def.label ?? def.defName, refs, symbols.Count == 0 ? null : symbols);
            var subject = def.defName + ":" + string.Join(',', refs.Select(r => r.Id));
            var envelope = new EventEnvelope(Capture.Tick, severity, payload, pawns);
            // a tale happens where its first pawn on a map stands
            if (placed is not null) envelope = Capture.Placed(envelope, placed.Map, placed.Position, PerceptionKind.Quiet);
            _ = AICoreMod.Events!.Record(envelope, subject);
        });
    }
}

// The social log. Pawn_InteractionsTracker.TryInteractWith, the counsel, convert and reassure abilities add a
// PlayLogEntry_Interaction; rituals and speeches add a PlayLogEntry_InteractionWithMany (a subclass with a recipient
// list) or a PlayLogEntry_InteractionSinglePawn. The entry's extra rule packs carry the outcome (a social fight broke
// out, a romance was accepted). What EventSeverity.Interaction scores above 0 is recorded: the vanilla list by name, a
// mod's def by what its thoughts and fight chance do (InteractionFactsReader) or the severity it declares.
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(PlayLog), nameof(PlayLog.Add))]
public static class PlayLog_Add_Patch
{
    public static void Postfix(LogEntry entry)
    {
        if (InteractionCapture.Held) return;
        InteractionCapture.Record(entry);
    }
}

// The interaction event the log hook writes, open to a feature mod that holds an interaction: while Held is set (a
// conversation mod's hold around TryInteractWith, game thread only) the hook leaves the entry alone, and the mod calls
// Record itself if the hold falls back to vanilla, so consolidation sees one event, not two.
public static class InteractionCapture
{
    public static bool Held { get; set; }

    // Writes the entry's Interaction event as the log hook would: only defs EventSeverity scores above 0, only with a colony
    // pawn on either side, with the initiator as Doer, the recipients as Subjects and the listeners around the
    // initiator. Returns the event's seq, or 0 when nothing was written.
    public static long Record(LogEntry entry)
    {
        var (def, initiator, packs) = entry switch
        {
            PlayLogEntry_Interaction interaction => (interaction.intDef, interaction.initiator, interaction.extraSentencePacks),
            PlayLogEntry_InteractionSinglePawn single => (single.intDef, single.initiator, single.extraSentencePacks),
            _ => (null, null, null),
        };
        if (def is null || initiator is null) return 0;
        var facts = InteractionFactsReader.Of(def);
        if (EventSeverity.Interaction(def.defName, facts: facts) == 0) return 0;
        long seq = 0;
        Capture.Run("PlayLog.Add", () =>
        {
            List<Pawn> recipients = entry switch
            {
                PlayLogEntry_InteractionWithMany many => many.recipients ?? [],
                PlayLogEntry_Interaction { recipient: { } one } => [one],
                _ => [],
            };
            if (!Capture.OfColony(Capture.Standing(initiator)) && !recipients.Exists(r => Capture.OfColony(Capture.Standing(r)))) return;
            var outcomes = Capture.Outcomes(packs);
            List<EventPawn> pawns = [new(initiator.thingIDNumber, PawnRole.Doer)];
            pawns.AddRange(recipients.Where(r => r != initiator).Take(Capture.MaxLookPawns).Select(r => new EventPawn(r.thingIDNumber, PawnRole.Subject)));
            if (initiator.Spawned) Witnesses.Add(pawns, initiator.Map, initiator.Position, PerceptionKind.Speech);
            var single = recipients.Count == 1 && entry is not PlayLogEntry_InteractionWithMany ? Capture.Ref(recipients[0]) : null;
            var payload = new EventPayload.Interaction(def.defName, def.label ?? def.defName, Capture.Ref(initiator), single, outcomes);
            var subject = $"{def.defName}:{initiator.ThingID}:{(single is null ? "many" : recipients[0].ThingID)}";
            var place = initiator.Spawned ? Capture.PlaceOf(initiator.Map, initiator.Position) : null;
            seq = AICoreMod.Events!.Record(new EventEnvelope(Capture.Tick, EventSeverity.Interaction(def.defName, outcomes, facts), payload, pawns) { Place = place }, subject);
        });
        return seq;
    }
}

// The Thought_Memory overload is the one every memory goes through (the ThoughtDef overload builds the thought and
// calls it). It sets the thought's pawn only once the pawn can have it, which is how the postfix tells a memory
// gained (or merged into an existing one) from one refused.
[PatchFeature("RWAI_FeatureMemories")]
[HarmonyPatch(typeof(MemoryThoughtHandler), nameof(MemoryThoughtHandler.TryGainMemory), [typeof(Thought_Memory), typeof(Pawn)])]
public static class MemoryThoughtHandler_TryGainMemory_Patch
{
    public static void Postfix(MemoryThoughtHandler __instance, Thought_Memory newThought, Pawn otherPawn)
    {
        if (__instance?.pawn is not { } pawn || newThought?.def is not { } def || !ReferenceEquals(newThought.pawn, pawn)) return;
        Capture.Run("MemoryThoughtHandler.TryGainMemory", () =>
        {
            var standing = Capture.Standing(pawn);
            if (standing is not (PawnStanding.Colonist or PawnStanding.Ward)) return;
            var mood = newThought.MoodOffset();
            var severity = EventSeverity.Thought(def.defName, mood);
            if (severity == 0) return;
            var other = otherPawn ?? newThought.otherPawn;
            var payload = new EventPayload.Thought(Capture.Ref(pawn), def.defName, newThought.LabelCap, (int)Math.Round(mood), Capture.RefOrNull(other));
            // the thinker's cell, live only: a thought is felt, not seen, so it gains no witnesses (a remark mod voices the
            // thinker alone)
            var place = pawn.Spawned ? Capture.PlaceOf(pawn.Map, pawn.Position) : null;
            _ = AICoreMod.Events!.Record(new EventEnvelope(Capture.Tick, severity, payload, new EventPawn(pawn.thingIDNumber, PawnRole.Subject)) { Place = place }, $"{def.defName}:{pawn.ThingID}");
        });
    }
}
