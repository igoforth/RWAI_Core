using AICore.Ledger;
using AICore.Perception;

namespace AICore.Tests;

public class PerceiversTests
{
    private static Observer At(int pawn, float x, float z, bool asleep = false, bool conscious = true, float sight = 1f, float hearing = 1f) =>
        new(pawn, x, z, conscious, asleep, sight, hearing);

    private static IReadOnlyList<EventPawn> Of(PerceptionKind kind, IEnumerable<Observer> observers, Func<Observer, bool>? canSee = null, Func<Observer, bool>? inEarshot = null, params int[] involved) =>
        Perceivers.Of(0, 0, PerceptionRange.For(kind), observers, canSee ?? (_ => true), inEarshot ?? (_ => true), involved);

    [Fact]
    public void Sight_reaches_twelve_cells_with_line_of_sight_and_scales_with_the_capacity()
    {
        var found = Of(PerceptionKind.Quiet, [At(1, 12, 0), At(2, 9, 9), At(3, 6, 0, sight: 0.5f), At(4, 7, 0, sight: 0.5f), At(5, 5, 0, sight: 0)],
            inEarshot: _ => false);
        Assert.Equal([(1, PawnRole.Witness), (3, PawnRole.Witness)], found.Select(p => (p.Pawn, p.Role)));
    }

    [Fact]
    public void A_wall_blocks_sight_but_not_a_sound_that_reaches_the_region()
    {
        var found = Of(PerceptionKind.Violence, [At(1, 3, 0), At(2, 17, 0), At(3, 3, 3)], canSee: o => o.Pawn != 3, inEarshot: o => o.Pawn != 2);
        Assert.Equal([(1, PawnRole.Witness), (3, PawnRole.Heard)], found.Select(p => (p.Pawn, p.Role)));
    }

    [Fact]
    public void Hearing_radius_depends_on_the_kind_and_the_capacity()
    {
        Observer[] observers = [At(1, 17.9f, 0), At(2, 9.9f, 0), At(3, 5.9f, 0), At(4, 5f, 0, hearing: 0.5f), At(5, 1, 0, hearing: 0)];
        static bool noSight(Observer _) => false;
        Assert.Equal([1, 2, 3, 4], Of(PerceptionKind.Violence, observers, noSight).Select(p => p.Pawn));
        Assert.Equal([2, 3, 4], Of(PerceptionKind.Speech, observers, noSight).Select(p => p.Pawn));
        Assert.Equal([3], Of(PerceptionKind.Quiet, observers, noSight).Select(p => p.Pawn));
    }

    [Fact]
    public void Seeing_and_hearing_takes_the_kinds_preferred_role()
    {
        Observer[] near = [At(1, 2, 0)];
        Assert.Equal(PawnRole.Witness, Of(PerceptionKind.Violence, near).Single().Role);
        Assert.Equal(PawnRole.Heard, Of(PerceptionKind.Speech, near).Single().Role);
        Assert.Equal(PawnRole.Witness, Of(PerceptionKind.Speech, near, inEarshot: _ => false).Single().Role);
    }

    [Fact]
    public void Sleepers_see_nothing_and_hear_only_loud_events_and_the_unconscious_perceive_nothing()
    {
        Observer[] observers = [At(1, 2, 0, asleep: true), At(2, 2, 0, conscious: false)];
        Assert.Equal([(1, PawnRole.Heard)], Of(PerceptionKind.Violence, observers).Select(p => (p.Pawn, p.Role)));
        Assert.Empty(Of(PerceptionKind.Speech, observers));
        Assert.Empty(Of(PerceptionKind.Quiet, observers));
    }

    [Fact]
    public void Involved_pawns_and_repeats_are_skipped_and_predicates_run_only_inside_the_radius()
    {
        var sightChecks = new List<int>();
        var found = Of(PerceptionKind.Quiet, [At(1, 1, 0), At(2, 2, 0), At(2, 2, 0), At(3, 40, 40)],
            canSee: o =>
            {
                sightChecks.Add(o.Pawn);
                return true;
            },
            inEarshot: _ => true,
            1);
        Assert.Equal([2], found.Select(p => p.Pawn));
        Assert.Equal([2], sightChecks);
    }
}
