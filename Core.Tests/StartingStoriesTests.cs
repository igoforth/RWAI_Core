using AICore.Profiles;

namespace AICore.Tests;

public class StartingStoriesTests
{
    private static readonly DateTime T0 = new(2026, 10, 21, 12, 0, 0, DateTimeKind.Utc);

    private static string Facts(string childhood = "Urbworld urchin", string? adulthood = "Mechanic", params string[] traits) =>
        StartingFingerprint.Of(childhood, adulthood, "Female", 31, traits.Length == 0 ? ["Kind:0", "Industriousness:2"] : traits, "Baseliner", [], SupportedLanguage.English);

    private static PawnOrigin Text(string text = "She grew up in the alleys.") => new(text, Language: SupportedLanguage.English);

    private static PawnOrigin Parts(PawnOrigin origin) => origin with { Childhood = "The alleys raised her.", Adulthood = "She fixed engines.", PartsLanguage = SupportedLanguage.English };

    [Fact]
    public void The_fingerprint_follows_backstories_and_traits_but_not_their_order()
    {
        Assert.Equal(Facts(traits: ["Kind:0", "Industriousness:2"]), Facts(traits: ["Industriousness:2", "Kind:0"]));
        Assert.NotEqual(Facts(), Facts(childhood: "Vatgrown slavegirl"));
        Assert.NotEqual(Facts(), Facts(adulthood: null));
        Assert.NotEqual(Facts(), Facts(traits: ["Kind:0"]));
        Assert.NotEqual(StartingFingerprint.Of("a", "b", "Male", 30, [], null, [], SupportedLanguage.English), StartingFingerprint.Of("a", "b", "Male", 31, [], null, [], SupportedLanguage.English));
        Assert.NotEqual(StartingFingerprint.Of("a", "b", "Male", 30, [], null, [], SupportedLanguage.English), StartingFingerprint.Of("a", "b", "Male", 30, [], null, [], SupportedLanguage.German));
    }

    [Fact]
    public void The_selected_pawn_starts_once_its_facts_have_settled()
    {
        var board = new StartingStoryBoard();
        Assert.Null(board.Observe(1, Facts(), T0));
        Assert.Null(board.Next(1, [1, 2], T0 + TimeSpan.FromSeconds(1), limit: 2));
        Assert.Equal(1, board.Next(1, [1, 2], T0 + StartingStoryBoard.Settle, limit: 2));
    }

    [Fact]
    public void Others_wait_longer_and_only_while_nothing_is_being_written()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Observe(2, Facts(), T0);
        _ = board.Observe(3, Facts(), T0);
        var later = T0 + StartingStoryBoard.BackgroundSettle;
        Assert.True(board.Started(1, Facts(), 10, later));
        // the selected pawn is being written: no other starts beside it
        Assert.Null(board.Next(1, [1, 2, 3], later, limit: 2));
        Assert.True(board.Failed(1, Facts(), 10, "down", later));
        Assert.Equal(2, board.Next(1, [1, 2, 3], later, limit: 2));
        Assert.Null(board.Next(1, [1, 2, 3], T0 + StartingStoryBoard.Settle, limit: 2));
    }

    [Fact]
    public void A_selected_pawn_still_settling_holds_the_others_back()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(2, Facts(), T0);
        var later = T0 + StartingStoryBoard.BackgroundSettle;
        _ = board.Observe(1, Facts(), later);
        Assert.Null(board.Next(1, [1, 2], later, limit: 2));
        Assert.Equal(1, board.Next(1, [1, 2], later + StartingStoryBoard.Settle, limit: 2));
    }

    [Fact]
    public void A_pawn_selected_while_another_is_written_starts_beside_it_within_the_limit()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Observe(2, Facts(), T0);
        var later = T0 + StartingStoryBoard.BackgroundSettle;
        Assert.True(board.Started(2, Facts(), 20, later));
        Assert.Equal(1, board.Next(1, [1, 2], later, limit: 2));
        Assert.Null(board.Next(1, [1, 2], later, limit: 1));
    }

    [Fact]
    public void A_story_goes_from_origin_to_split_to_ready()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        Assert.True(board.Started(1, Facts(), 7, T0));
        Assert.Null(board.OriginFor(1, Facts()));
        Assert.True(board.OriginWritten(1, Facts(), 7, Text(), T0));
        Assert.Equal(StartingPhase.Split, board.Of(1)!.Phase);
        Assert.Equal(Text().Text, board.OriginFor(1, Facts())!.Text);
        Assert.True(board.SplitStarted(1, Facts(), 8));
        Assert.False(board.SplitWritten(1, Facts(), 7, Parts(Text()), T0));
        Assert.True(board.SplitWritten(1, Facts(), 8, Parts(Text()), T0));
        Assert.Equal(StartingPhase.Ready, board.Of(1)!.Phase);
        Assert.Equal("She fixed engines.", board.OriginFor(1, Facts())!.For(adulthood: true));
        Assert.Equal(1, board.ReadyCount);
        Assert.Equal(0, board.WritingCount);
    }

    [Fact]
    public void A_change_while_writing_hands_back_the_job_and_drops_its_answer()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        Assert.True(board.Started(1, Facts(), 7, T0));
        Assert.Equal(7u, board.Observe(1, Facts(childhood: "Vatgrown slavegirl"), T0));
        Assert.False(board.OriginWritten(1, Facts(), 7, Text(), T0));
        Assert.False(board.Failed(1, Facts(), 7, "cancelled", T0));
        Assert.Equal(StartingPhase.Waiting, board.Of(1)!.Phase);
        Assert.Null(board.OriginFor(1, Facts(childhood: "Vatgrown slavegirl")));
    }

    [Fact]
    public void Facts_coming_back_to_a_finished_story_get_it_back_at_once()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Started(1, Facts(), 7, T0);
        _ = board.OriginWritten(1, Facts(), 7, Text(), T0);
        _ = board.SplitStarted(1, Facts(), 8);
        _ = board.SplitWritten(1, Facts(), 8, Parts(Text()), T0);
        Assert.Null(board.Observe(1, Facts(adulthood: "Bartender"), T0));
        Assert.Equal(StartingPhase.Waiting, board.Of(1)!.Phase);
        Assert.Null(board.Observe(1, Facts(), T0));
        Assert.Equal(StartingPhase.Ready, board.Of(1)!.Phase);
        Assert.Equal("The alleys raised her.", board.OriginFor(1, Facts())!.Childhood);
    }

    [Fact]
    public void Pawns_no_longer_listed_are_forgotten_with_their_jobs()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Observe(2, Facts(), T0);
        _ = board.Started(2, Facts(), 9, T0);
        Assert.Equal([9u], board.Retain([1]));
        Assert.Null(board.Of(2));
        Assert.Equal(1, board.Count);
    }

    [Fact]
    public void A_retry_is_due_at_once_and_the_old_job_cannot_fail_it()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Started(1, Facts(), 7, T0);
        Assert.True(board.Retry(1, T0, out var cancel));
        Assert.Equal(7u, cancel);
        Assert.False(board.Failed(1, Facts(), 7, "cancelled", T0));
        Assert.Equal(1, board.Next(1, [1], T0, limit: 1));
    }

    [Fact]
    public void A_failed_split_keeps_the_origin_for_the_game()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Started(1, Facts(), 7, T0);
        _ = board.OriginWritten(1, Facts(), 7, Text(), T0);
        _ = board.SplitStarted(1, Facts(), 8);
        Assert.True(board.Failed(1, Facts(), 8, "down", T0));
        Assert.Equal(StartingPhase.Failed, board.Of(1)!.Phase);
        Assert.True(board.OriginFor(1, Facts())!.NeedsSplit);
    }

    [Fact]
    public void Genes_count_in_the_fingerprint()
    {
        Assert.NotEqual(StartingFingerprint.Of("a", "b", "Male", 30, [], "Custom", ["Ears_Pointed"], SupportedLanguage.English),
            StartingFingerprint.Of("a", "b", "Male", 30, [], "Custom", ["Ears_Human"], SupportedLanguage.English));
    }

    [Fact]
    public void A_story_written_too_long_fails_and_frees_the_others()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Observe(2, Facts(), T0);
        _ = board.Started(1, Facts(), 7, T0);
        Assert.Empty(board.Overdue(T0 + TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3)));
        var late = T0 + TimeSpan.FromMinutes(3);
        Assert.Equal([7u], board.Overdue(late, TimeSpan.FromMinutes(3)));
        Assert.Equal(StartingPhase.Failed, board.Of(1)!.Phase);
        Assert.False(board.OriginWritten(1, Facts(), 7, Text(), late));
        Assert.Equal(2, board.Next(1, [1, 2], late, limit: 1));
    }

    [Fact]
    public void Clear_hands_back_every_job_in_flight()
    {
        var board = new StartingStoryBoard();
        _ = board.Observe(1, Facts(), T0);
        _ = board.Observe(2, Facts(), T0);
        _ = board.Started(1, Facts(), 7, T0);
        _ = board.Started(2, Facts(), 8, T0);
        Assert.Equal([7u, 8u], board.Clear().Order());
        Assert.Equal(0, board.Count);
    }
}
