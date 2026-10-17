using AICore.Ledger;
using RimWorld;
using Verse;

namespace AICore.Perception;

// The game side of Perceivers: the colony's humanlikes on the event's map as observers, GenSight for line of
// sight, and GenClamor's region walk for earshot. Game thread only, called from a hook's postfix. Public for the
// feature mods that record who heard them (a conversation's listeners).
public static class Witnesses
{
    // GenClamor.DoClamor's cap on the regions a sound walks through. RegionTraverser counts only regions that are not
    // doorways toward it (ShouldCountRegion), the origin included, so the reached set holds up to this many room
    // regions plus every door region crossed on the way.
    public const int MaxEarshotRegions = 15;

    public static IReadOnlyList<EventPawn> Around(Map? map, IntVec3 cell, PerceptionKind kind, IReadOnlyCollection<int> involved)
    {
        if (map is null || !cell.IsValid || !cell.InBounds(map)) return [];
        var range = PerceptionRange.For(kind);
        var byId = new Dictionary<int, Pawn>();
        var observers = new List<Observer>();
        foreach (var pawn in map.mapPawns.AllHumanlikeSpawned)
        {
            if (!Capture.OfColony(Capture.Standing(pawn))) continue;
            byId[pawn.thingIDNumber] = pawn;
            observers.Add(Read(pawn));
        }
        // the walk runs once, and only when an observer is inside the hearing radius
        HashSet<int>? earshot = null;
        return Perceivers.Of(
            cell.x,
            cell.z,
            range,
            observers,
            observer => GenSight.LineOfSight(cell, byId[observer.Pawn].Position, map, skipFirstCell: true),
            observer => (earshot ??= Earshot(map, cell)).Contains(byId[observer.Pawn].GetRegion()?.id ?? -1),
            involved);
    }

    // Appends the perceivers of an event at the cell to its pawns, skipping those already involved.
    internal static void Add(List<EventPawn> pawns, Map? map, IntVec3 cell, PerceptionKind kind) =>
        pawns.AddRange(Around(map, cell, kind, pawns.Select(p => p.Pawn).ToHashSet()));

    private static Observer Read(Pawn pawn)
    {
        var capacities = pawn.health.capacities;
        var conscious = capacities.CanBeAwake;
        var asleep = conscious && pawn.CurJob is not null && pawn.jobs.curDriver is { asleep: true };
        var sight = PawnUtility.IsBiologicallyOrArtificiallyBlind(pawn) ? 0f : capacities.GetLevel(PawnCapacityDefOf.Sight);
        return new Observer(pawn.thingIDNumber, pawn.Position.x, pawn.Position.z, conscious, asleep, sight, capacities.GetLevel(PawnCapacityDefOf.Hearing));
    }

    // The regions a sound from the cell reaches: GenClamor's breadth-first walk, entering a region only through an
    // open door or none, at most MaxEarshotRegions. A door cell has a region of its own (RegionType.Portal is in
    // Set_Passable); only an impassable cell has none, and a pawn never stands in one, so an empty set means no one.
    private static HashSet<int> Earshot(Map map, IntVec3 cell)
    {
        var reached = new HashSet<int>();
        var start = cell.GetRegion(map);
        if (start is null) return reached;
        RegionTraverser.BreadthFirstTraverse(start, (_, to) => to.door is null || to.door.Open, region =>
        {
            _ = reached.Add(region.id);
            return false;
        }, MaxEarshotRegions);
        return reached;
    }
}
