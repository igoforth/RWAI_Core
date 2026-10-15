using System.Runtime.InteropServices;
using AICore.Ledger;

namespace AICore.Perception;

// How an event reaches the pawns around it.
public enum PerceptionKind
{
    // Harm: a death, a downing by violence, an aggressive break, a fight. Loud enough to reach a sleeper's ears.
    Violence,
    // An interaction: what matters is hearing the words, so a pawn who both saw and heard it counts as Heard.
    Speech,
    // Everything else that happens to a pawn in place: a quiet break, a collapse from illness.
    Quiet,
}

// The reach of one kind of event at full Sight and Hearing, in cells. Each radius scales linearly with the
// observer's capacity clamped to 0..1, as GenClamor scales its radius by Hearing; 0 means the sense is absent.
//  - Sight 12 is ThoughtUtility.Witnessed, the game's own test for having seen a death (with line of sight).
//  - Violence is heard at 18, GenClamor's radius for external-violence damage (ClamorDefOf.Harm,
//    Pawn_HealthTracker.PreApplyDamage). Speech at 10 is RimTalk's overhearing radius (InteractionLogPatch.cs),
//    between vanilla's interaction range (SocialInteractionUtility.MaxInteractRange, 6) and a shout. Quiet events
//    carry 6, the interaction range.
[StructLayout(LayoutKind.Auto)]
public readonly record struct PerceptionRange(float Sight, float Hearing, bool Loud, bool PreferHeard)
{
    public static PerceptionRange For(PerceptionKind kind) => kind switch
    {
        PerceptionKind.Violence => new(12f, 18f, Loud: true, PreferHeard: false),
        PerceptionKind.Speech => new(12f, 10f, Loud: false, PreferHeard: true),
        _ => new(12f, 6f, Loud: false, PreferHeard: false),
    };
}

// A pawn who might perceive an event, as plain values read on the game thread. Conscious is
// health.capacities.CanBeAwake; Asleep is the current job driver's asleep flag (RestUtility.Awake reads the same two).
// Sight is 0 for a pawn the game treats as blind (PawnUtility.IsBiologicallyOrArtificiallyBlind).
[StructLayout(LayoutKind.Auto)]
public readonly record struct Observer(int Pawn, float X, float Z, bool Conscious, bool Asleep, float Sight, float Hearing);

// Who perceived an event at (x, z), and how. The rule is vanilla's, made per pawn:
//  - Witness: awake, not blind, within the sight radius times Sight, with line of sight (canSee).
//  - Heard: conscious, within the hearing radius times Hearing, in a region the sound reaches (inEarshot: GenClamor's
//    walk through open doors only, capped at its 15 regions). Asleep pawns hear only loud events, as vanilla's clamor
//    reaches sleepers; an unconscious pawn perceives nothing.
// A pawn who both saw and heard gets the kind's preferred role. Pawns already involved in the event keep their own
// role and are skipped. The predicates run only for pawns inside the radius, so the cost per event is bounded by the
// observers on the map and line-of-sight walks by those near enough to need one.
public static class Perceivers
{
    public static IReadOnlyList<EventPawn> Of(
        float x,
        float z,
        PerceptionRange range,
        IEnumerable<Observer> observers,
        Func<Observer, bool> canSee,
        Func<Observer, bool> inEarshot,
        IReadOnlyCollection<int>? involved = null)
    {
        ArgumentNullException.ThrowIfNull(observers);
        ArgumentNullException.ThrowIfNull(canSee);
        ArgumentNullException.ThrowIfNull(inEarshot);
        var found = new List<EventPawn>();
        foreach (var observer in observers)
        {
            if (!observer.Conscious || (involved?.Contains(observer.Pawn) ?? false) || found.Exists(p => p.Pawn == observer.Pawn)) continue;
            var distanceSquared = ((observer.X - x) * (observer.X - x)) + ((observer.Z - z) * (observer.Z - z));
            var saw = !observer.Asleep && Within(distanceSquared, range.Sight, observer.Sight) && canSee(observer);
            var heard = (!observer.Asleep || range.Loud) && Within(distanceSquared, range.Hearing, observer.Hearing) && inEarshot(observer);
            if (saw && heard) found.Add(new EventPawn(observer.Pawn, range.PreferHeard ? PawnRole.Heard : PawnRole.Witness));
            else if (saw) found.Add(new EventPawn(observer.Pawn, PawnRole.Witness));
            else if (heard) found.Add(new EventPawn(observer.Pawn, PawnRole.Heard));
        }
        return found;
    }

    private static bool Within(float distanceSquared, float radius, float capacity)
    {
        var reach = radius * Math.Clamp(capacity, 0f, 1f);
        return reach > 0f && distanceSquared <= reach * reach;
    }
}
