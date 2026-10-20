namespace AICore.Profiles;

// Who is a person to RimWorldAI: who gets a profile (origin, persona, saga), the Profile tab, an encounter row and
// consolidated memories. Every humanlike race counts, flesh or not (androids, synths, a mechanical race), unless its
// race def says otherwise through RWAIProfileExtension (declared), which also lets a race that is not humanlike in.
// The game adapter (ProfileService.Eligible) reads the two facts; everything that profiles a pawn asks it.
public static class ProfileEligibility
{
    public static bool For(bool humanlike, bool? declared) => declared ?? humanlike;
}

// How a pawn came to the colony when it was not met: born there (a colony child, whose origin is its birth), made
// there (built, printed or grown as a grown body: an android from a creation station, a vat-grown adult), or neither.
public enum ColonyBeginning
{
    None,
    Born,
    Made,
}

// The facts that tell a pawn the colony made from one it met, read when its encounter row would be written outside
// every incident and quest scope (EncounterRecorder.Ensure). Its whole biological life spent as the colony's
// (WholeLifeColonist) means born there, unless its body is grown beyond its years (Grown: an adult's life stage below
// the race's adult age, as a creation station's android that starts at age 0); a colony-child backstory always means
// born. Otherwise a free colonist who is not a founder, that no incident or quest scope brought (Framed), standing on a
// home map and a colonist for no more than a day (JustJoined), appeared there without being met: made.
public sealed record BeginningFacts(
    bool ColonyChildBackstory,
    bool WholeLifeColonist,
    bool Grown,
    bool FreeColonist,
    bool Founder,
    bool Framed,
    bool OnHomeMap,
    bool JustJoined);

public static class ColonyBeginnings
{
    public static ColonyBeginning Of(BeginningFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.ColonyChildBackstory) return ColonyBeginning.Born;
        if (facts.WholeLifeColonist) return facts.Grown ? ColonyBeginning.Made : ColonyBeginning.Born;
        if (facts.FreeColonist && !facts.Founder && !facts.Framed && facts.OnHomeMap && facts.JustJoined) return ColonyBeginning.Made;
        return ColonyBeginning.None;
    }
}
