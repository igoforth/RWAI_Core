using System.Globalization;
using RimWorld;
using Verse;

namespace AICore.Bridge;

// A pawn by thing id number, ThingID, short label or full name, over everything alive on the maps, in caravans and
// in transit. Game thread only.
public static class PawnLookup
{
    public static IReadOnlyList<Pawn> Find(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var text = query.Trim();
        if (text.Length == 0 || Current.ProgramState != ProgramState.Playing) return [];
        var all = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            var byId = all.Where(p => p.thingIDNumber == id).ToList();
            if (byId.Count > 0) return byId;
        }
        var exact = all.Where(p => Matches(p, text, StringComparison.OrdinalIgnoreCase)).ToList();
        return exact;
    }

    private static bool Matches(Pawn pawn, string text, StringComparison comparison) =>
        string.Equals(pawn.ThingID, text, comparison)
        || string.Equals(pawn.LabelShort, text, comparison)
        || string.Equals(pawn.Name?.ToStringFull, text, comparison)
        || string.Equals(pawn.Name?.ToStringShort, text, comparison);

    public static object Describe(Pawn pawn)
    {
        ArgumentNullException.ThrowIfNull(pawn);
        return new
        {
            id = pawn.thingIDNumber,
            thingId = pawn.ThingID,
            name = pawn.LabelShort,
            fullName = pawn.Name?.ToStringFull,
            faction = pawn.Faction?.Name,
            colonist = pawn.IsColonist,
            map = pawn.Map?.uniqueID,
            dead = pawn.Dead,
            downed = pawn.Downed,
        };
    }
}
