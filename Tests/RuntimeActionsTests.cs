namespace AICore.Tests;

public class RuntimeActionsTests
{
    [Fact]
    public void Disabled_and_installed_offers_start_with_update_and_reset_behind_the_menu()
    {
        var actions = RuntimeActions.For(RuntimeState.Disabled, installed: true);

        Assert.Equal(RuntimeAction.Start, actions.Primary);
        Assert.True(actions.PrimaryActive);
        Assert.Null(actions.Secondary);
        Assert.Equal([RuntimeAction.Update, RuntimeAction.Reset], actions.Overflow);
        Assert.Equal(1, actions.ButtonCount);
    }

    [Fact]
    public void Disabled_and_not_installed_offers_install_only()
    {
        var actions = RuntimeActions.For(RuntimeState.Disabled, installed: false);

        Assert.Equal(RuntimeAction.Install, actions.Primary);
        Assert.True(actions.PrimaryActive);
        Assert.Null(actions.Secondary);
        Assert.Empty(actions.Overflow);
    }

    [Theory]
    [InlineData(RuntimeState.CheckingUpdate, true)]
    [InlineData(RuntimeState.Installing, false)]
    [InlineData(RuntimeState.Installing, true)]
    [InlineData(RuntimeState.Starting, true)]
    public void Transient_states_offer_stop_only(RuntimeState state, bool installed)
    {
        var actions = RuntimeActions.For(state, installed);

        Assert.Equal(RuntimeAction.Stop, actions.Primary);
        Assert.True(actions.PrimaryActive);
        Assert.Null(actions.Secondary);
        Assert.Empty(actions.Overflow);
    }

    [Fact]
    public void Online_offers_stop_and_restart_with_update_behind_the_menu()
    {
        var actions = RuntimeActions.For(RuntimeState.Online, installed: true);

        Assert.Equal(RuntimeAction.Stop, actions.Primary);
        Assert.Equal(RuntimeAction.Restart, actions.Secondary);
        Assert.Equal([RuntimeAction.Update], actions.Overflow);
        Assert.Equal(2, actions.ButtonCount);
    }

    [Fact]
    public void Stopping_shows_a_greyed_stop()
    {
        var actions = RuntimeActions.For(RuntimeState.Stopping, installed: true);

        Assert.Equal(RuntimeAction.Stop, actions.Primary);
        Assert.False(actions.PrimaryActive);
        Assert.Null(actions.Secondary);
        Assert.Empty(actions.Overflow);
    }

    [Fact]
    public void Faulted_offers_restart_and_stop_with_reset_and_the_log_folder_behind_the_menu()
    {
        var actions = RuntimeActions.For(RuntimeState.Faulted, installed: true);

        Assert.Equal(RuntimeAction.Restart, actions.Primary);
        Assert.True(actions.PrimaryActive);
        Assert.Equal(RuntimeAction.Stop, actions.Secondary);
        Assert.Equal([RuntimeAction.Reset, RuntimeAction.OpenLogFolder], actions.Overflow);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_state_has_a_primary_action(bool installed)
    {
        foreach (var state in Enum.GetValues<RuntimeState>())
            Assert.NotNull(RuntimeActions.For(state, installed).Primary);
    }
}
