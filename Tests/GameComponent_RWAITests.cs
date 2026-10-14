using AICore.Ledger;

namespace AICore.Tests;

public class GameComponent_RWAITests : LedgerTest
{
    // The game constructs components with Activator.CreateInstance(type, game); outside the game there is no Game.
    private static GameComponent_RWAI NewComponent() => new(game: null!);

    [Fact]
    public void Starts_without_a_token()
    {
        var component = NewComponent();
        Assert.Null(component.Token);
        Assert.Equal("", component.TimelineId);
        Assert.Equal(0, component.Watermark);
        Assert.False(component.HasSnapshot);
        Assert.Equal(1, GameComponent_RWAI.TokenVersion);
    }

    [Fact]
    public void Resolution_becomes_the_token()
    {
        var component = NewComponent();
        component.ApplyResolution(new TimelineResolution(TimelineOutcome.Forked, "child", 42, "parent", 42));
        Assert.Equal(new SaveToken("child", 42), component.Token);
    }

    [Fact]
    public void Save_without_a_session_keeps_the_token_and_stamps_the_version()
    {
        var component = NewComponent();
        component.ApplyResolution(new TimelineResolution(TimelineOutcome.Continued, "t", 7, null, null));
        component.PrepareForSave(null, "save", includeSnapshot: true, "1.2.3.4", DateTime.UtcNow);

        Assert.Equal(new SaveToken("t", 7), component.Token);
        Assert.Equal(GameComponent_RWAI.TokenVersion, component.StoredTokenVersion);
        Assert.Equal("1.2.3.4", component.ModVersion);
        Assert.False(component.HasSnapshot);
    }

    [Fact]
    public async Task Save_with_a_session_records_the_watermark_counts_and_snapshot()
    {
        await using var session = OpenSession(OpenFile());
        _ = session.SetState("art", "S1", "{}");
        _ = session.Append(Note(1, "a", 3));
        var component = NewComponent();

        component.PrepareForSave(session, "save", includeSnapshot: true, "v", DateTime.UtcNow);
        Assert.Equal(new SaveToken(session.TimelineId, 2), component.Token);
        Assert.Equal(1, component.StateCount);
        Assert.Equal(1, component.EventCount);
        Assert.True(component.HasSnapshot);

        _ = session.Append(Note(2, "b", 3));
        component.PrepareForSave(session, "save", includeSnapshot: false, "v", DateTime.UtcNow);
        Assert.Equal(new SaveToken(session.TimelineId, 3), component.Token);
        Assert.Equal(1, component.StateCount);
        Assert.Equal(2, component.EventCount);
        Assert.False(component.HasSnapshot);
    }
}
