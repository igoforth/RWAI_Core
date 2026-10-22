using System.Globalization;

namespace AICore.Conversations;

// The kinds of moment that cannot wait: someone the speaker cares for lying downed nearby, a death on the map a short
// while ago of someone it knew, enemies on the map.
public enum UrgentKind
{
    Downed,
    Died,
    Threat,
}

// One moment around a speaker, as the game read it: Subject is the pawn it is about (the map's id for a threat),
// TicksLeft a downed pawn's time until it bleeds out (null when it does not bleed out soon), Ago the ticks since a death.
public sealed record UrgentMoment(UrgentKind Kind, int Subject, int? TicksLeft = null, long Ago = 0);

// What cannot wait as conversation topics (TopicKind.Urgent): who counts, how they are ordered and keyed. The mod reads
// the map and renders each moment as a TopicSituation in the game's language; the pool weighs it UrgentBase.
public static class UrgentTopics
{
    // closeness from which a downed pawn is the speaker's concern: kin (0.6), a friend (0.65), close family and a lover
    public const double CaresFrom = 0.6;
    // how near a downed pawn lies to be "nearby", in cells
    public const float Radius = 30f;
    // a death counts for four in-game hours
    public const long DeathWindowTicks = 10_000;
    // vanilla's health tab says "won't bleed out soon" from a day
    public const int BleedingOutTicks = 60_000;
    public const int MaxItems = 3;

    public static bool Cares(double closeness) => closeness >= CaresFrom;

    // Whether the time until it bleeds out is worth saying (HealthUtility.TicksUntilDeathDueToBloodLoss).
    public static int? Bleeding(int ticksUntilDeath) => ticksUntilDeath < BleedingOutTicks ? Math.Max(0, ticksUntilDeath) : null;

    public static bool Recent(long ago) => ago is >= 0 and <= DeathWindowTicks;

    // The told-index key of a moment: the same downed pawn, death or threat is one item from talk to talk.
    public static string Key(UrgentMoment moment)
    {
        ArgumentNullException.ThrowIfNull(moment);
        var word = moment.Kind switch
        {
            UrgentKind.Downed => "downed",
            UrgentKind.Died => "died",
            _ => "threat",
        };
        return word + ":" + moment.Subject.ToString(CultureInfo.InvariantCulture);
    }

    // The moments a speaker may bring up, most pressing first, MaxItems at most: the downed bleeding out soonest (then the
    // others downed), the newest deaths, then a threat.
    public static IReadOnlyList<UrgentMoment> Pick(IEnumerable<UrgentMoment> moments)
    {
        ArgumentNullException.ThrowIfNull(moments);
        return
        [
            .. moments
                .Where(m => m.Kind != UrgentKind.Died || Recent(m.Ago))
                .DistinctBy(Key)
                .OrderBy(m => m.Kind)
                .ThenBy(m => m.TicksLeft ?? int.MaxValue)
                .ThenBy(m => m.Ago)
                .ThenBy(m => m.Subject)
                .Take(MaxItems),
        ];
    }
}

// The deaths of the session the feed wrote, per map, while they are recent (UrgentTopics.DeathWindowTicks): what a
// conversation's urgent topics read, since a body may be gone (buried, burned) before the talk. Live only, never saved;
// game thread only.
public sealed class RecentDeaths
{
    private readonly List<(int Map, int Pawn, long Tick)> deaths = [];

    public int Count => deaths.Count;

    public void Died(int map, int pawn, long tick)
    {
        _ = deaths.RemoveAll(d => d.Pawn == pawn || tick - d.Tick > UrgentTopics.DeathWindowTicks);
        deaths.Add((map, pawn, tick));
    }

    // The map's deaths inside the window before tick, newest first.
    public IReadOnlyList<(int Pawn, long Tick)> On(int map, long tick) =>
        [.. deaths.Where(d => d.Map == map && UrgentTopics.Recent(tick - d.Tick)).OrderByDescending(d => d.Tick).Select(d => (d.Pawn, d.Tick))];

    public void Clear() => deaths.Clear();
}
