using AICore.Conversations;

namespace AICore.Tests;

public class SituationRulesTests
{
    [Fact]
    public void Two_fighters_who_can_speak_talk_downed_or_not()
    {
        var plan = SituationRules.Aftermath(SpeakerState.Speaks, SpeakerState.Speaks, sameMap: true);
        Assert.Equal(AftermathShape.Dyad, plan.Shape);
        Assert.Null(plan.Skip);
    }

    [Theory]
    [InlineData(SpeakerState.Speaks, SpeakerState.Unconscious, 0)]
    [InlineData(SpeakerState.Speaks, SpeakerState.Dead, 0)]
    [InlineData(SpeakerState.Unconscious, SpeakerState.Speaks, 1)]
    [InlineData(SpeakerState.Dead, SpeakerState.Speaks, 1)]
    public void The_one_still_standing_speaks_alone_over_the_one_knocked_out(SpeakerState first, SpeakerState second, int speaker)
    {
        var plan = SituationRules.Aftermath(first, second, sameMap: true);
        Assert.Equal(AftermathShape.Alone, plan.Shape);
        Assert.Equal(speaker, plan.Speaker);
    }

    [Theory]
    [InlineData(SpeakerState.Unconscious, SpeakerState.Unconscious, true, "unconscious")]
    [InlineData(SpeakerState.Speaks, SpeakerState.Silent, true, "silent")]
    [InlineData(SpeakerState.Silent, SpeakerState.Dead, true, "dead")]
    [InlineData(SpeakerState.Speaks, SpeakerState.Speaks, false, "different maps")]
    public void Nothing_is_voiced_when_no_one_can_speak_over_it_and_the_feed_says_why(SpeakerState first, SpeakerState second, bool sameMap, string reason)
    {
        var plan = SituationRules.Aftermath(first, second, sameMap);
        Assert.Equal(AftermathShape.None, plan.Shape);
        Assert.Contains(reason, plan.Skip, StringComparison.Ordinal);
    }

    [Fact]
    public void A_late_reply_to_an_interaction_does_not_play_but_a_late_situation_line_does_while_the_moment_holds()
    {
        Assert.True(ConversationPlayback.Plays(accompanies: false, 5, alive: true, sameMap: true, near: true, momentHolds: true));
        Assert.Equal("the reply came after 21.0 s", ConversationPlayback.NotPlayed(accompanies: false, ConversationPlayback.LateSeconds + 1, alive: true, sameMap: true, near: true, momentHolds: true));
        // the break line that took 43.8 s on a reasoning model
        Assert.True(ConversationPlayback.Plays(accompanies: true, 43.8, alive: true, sameMap: true, near: true, momentHolds: true));
        Assert.Equal("the moment passed", ConversationPlayback.NotPlayed(accompanies: true, 3, alive: true, sameMap: true, near: true, momentHolds: false));
        Assert.Equal("a speaker died", ConversationPlayback.NotPlayed(accompanies: true, 3, alive: false, sameMap: true, near: true, momentHolds: true));
        Assert.Equal("the speakers are on different maps", ConversationPlayback.NotPlayed(accompanies: true, 3, alive: true, sameMap: false, near: false, momentHolds: true));
    }

    [Fact]
    public void An_aftermath_plays_over_fighters_apart_or_carried_off_but_an_interaction_s_reply_needs_them_near()
    {
        // a downed fighter rescued to bed, the other back at work: the situation still plays where each stands
        Assert.Null(ConversationPlayback.NotPlayed(accompanies: true, 5, alive: true, sameMap: true, near: false, momentHolds: true));
        Assert.Equal("the speakers moved apart", ConversationPlayback.NotPlayed(accompanies: false, 5, alive: true, sameMap: true, near: false, momentHolds: true));
    }

    [Fact]
    public void The_lone_aftermath_is_a_monologue_of_the_fight_s_trigger()
    {
        var spec = ConversationCatalog.FightAftermathAlone;
        Assert.True(spec.Monologue);
        Assert.Equal(ConversationCatalog.FightAftermath.Trigger, spec.Trigger);
        Assert.Equal(LineBounds.Monologue(spec.Budget), ConversationCatalog.Lines(spec, fightRolled: false));
        Assert.Empty(spec.DyadSides());
        Assert.Null(ConversationCatalog.For(spec.Def));
    }
}
