using System.Diagnostics;
using System.Globalization;
using AICore.Ledger;
using RimWorld;
using Verse;

namespace AICore.Perception;

// The game side of Perceivers: the colony's humanlikes on the event's map as observers, GenSight for line of
// sight, and GenClamor's region walk for earshot. Game thread only, called from a hook's postfix.
internal static class Witnesses
{
    // GenClamor.DoClamor's cap on the regions a sound walks through.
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
        HashSet<int>? earshot = null;
        var started = Stopwatch.GetTimestamp();
        var sightChecks = 0;
        var found = Perceivers.Of(
            cell.x,
            cell.z,
            range,
            observers,
            observer =>
            {
                sightChecks++;
                return GenSight.LineOfSight(cell, byId[observer.Pawn].Position, map, skipFirstCell: true);
            },
            observer => (earshot ??= Earshot(map, cell)).Contains(byId[observer.Pawn].GetRegion()?.id ?? -1),
            involved);
        LogTool.Debug($"Perceivers {kind} at {cell}: {observers.Count} observers, {found.Count} perceived ({found.Count(p => p.Role == PawnRole.Witness)} saw, {found.Count(p => p.Role == PawnRole.Heard)} heard), "
            + $"{sightChecks} sight checks, {earshot?.Count.ToString(CultureInfo.InvariantCulture) ?? "no"} earshot regions, {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.###} ms");
        return found;
    }

    // Appends the perceivers of an event at the cell to its pawns, skipping those already involved.
    public static void Add(List<EventPawn> pawns, Map? map, IntVec3 cell, PerceptionKind kind) =>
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
    // open door or none, at most MaxEarshotRegions.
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
