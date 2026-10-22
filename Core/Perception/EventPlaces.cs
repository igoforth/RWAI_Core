using AICore.Ledger;

namespace AICore.Perception;

// Where an event happened and how far it carries, for the hooks that learn a place only from what the game did around
// them (an incident's spawns, a letter's look targets). Pure: the game side reads the cells, these rules pick one.
public static class EventPlaces
{
    // The place among `places` nearest the centroid of those on the map that holds the most of them (the lower map id
    // among equals), so a raid split over two edges still names a cell someone stands on rather than a wall between
    // them. Null for none.
    public static EventPlace? Center(IReadOnlyList<EventPlace> places)
    {
        ArgumentNullException.ThrowIfNull(places);
        if (places.Count == 0) return null;
        var map = places.GroupBy(p => p.Map).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        var on = places.Where(p => p.Map == map).ToList();
        var (x, z) = (on.Average(p => (double)p.X), on.Average(p => (double)p.Z));
        return on.OrderBy(p => ((p.X - x) * (p.X - x)) + ((p.Z - z) * (p.Z - z))).ThenBy(p => p.X).ThenBy(p => p.Z).First();
    }

    // How an incident reaches the pawns around its place: a threat (a raid, an infestation, a manhunter pack) is the
    // noise of violence, anything else (a trader, a wanderer, a cargo pod) carries only as far as a quiet event.
    public static PerceptionKind ForIncident(string? category) => category switch
    {
        "ThreatBig" or "ThreatSmall" or "DeepDrillInfestation" => PerceptionKind.Violence,
        _ => PerceptionKind.Quiet,
    };

    // A letter by the urgency the game gives it: one that pauses for a threat is loud.
    public static PerceptionKind ForLetter(LetterUrgency urgency) =>
        urgency is LetterUrgency.MajorThreat or LetterUrgency.AnyThreat ? PerceptionKind.Violence : PerceptionKind.Quiet;

    // A message by its MessageTypeDef: threats and deaths are loud.
    public static PerceptionKind ForMessage(string? messageType) => messageType switch
    {
        "ThreatBig" or "ThreatSmall" or "PawnDeath" => PerceptionKind.Violence,
        _ => PerceptionKind.Quiet,
    };

    // A pawn carried off: a raider's grab is the noise of violence, anyone else's carry is seen, not heard.
    public static PerceptionKind ForCarriedOff(bool hostile) => hostile ? PerceptionKind.Violence : PerceptionKind.Quiet;
}
