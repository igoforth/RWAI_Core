namespace AICore.Tests;

public class DataMigrationsTests
{
    private sealed class FakeData : IVersionedData
    {
        public int Version { get; set; }
        public List<string> Applied { get; } = [];
    }

    private sealed class Step(int from, int to) : IDataMigration<FakeData>
    {
        public int From => from;
        public int To => to;
        public void Apply(FakeData data)
        {
            Assert.Equal(From, data.Version);
            data.Applied.Add($"{From}->{To}");
        }
    }

    [Fact]
    public void Applies_steps_in_version_order_regardless_of_listing_order()
    {
        var data = new FakeData();
        var applied = DataMigrations.Run(data, [new Step(2, 3), new Step(0, 1), new Step(1, 2)], currentVersion: 3);

        Assert.Equal(["0->1", "1->2", "2->3"], data.Applied);
        Assert.Equal(3, data.Version);
        Assert.Equal([0, 1, 2], applied.Select(step => step.From));
    }

    [Fact]
    public void Starts_from_the_stored_version()
    {
        var data = new FakeData { Version = 1 };
        _ = DataMigrations.Run(data, [new Step(0, 1), new Step(1, 2)], currentVersion: 2);

        Assert.Equal(["1->2"], data.Applied);
        Assert.Equal(2, data.Version);
    }

    [Fact]
    public void Is_idempotent_once_current()
    {
        var data = new FakeData();
        _ = DataMigrations.Run(data, [new Step(0, 1)], currentVersion: 1);
        var second = DataMigrations.Run(data, [new Step(0, 1)], currentVersion: 1);

        Assert.Empty(second);
        Assert.Equal(["0->1"], data.Applied);
        Assert.Equal(1, data.Version);
    }

    [Fact]
    public void Nothing_to_do_without_migrations_at_version_zero()
    {
        var data = new FakeData();
        Assert.Empty(DataMigrations.Run(data, [], currentVersion: 0));
        Assert.Equal(0, data.Version);
    }

    [Fact]
    public void Gap_in_the_chain_is_rejected_before_anything_runs()
    {
        var data = new FakeData();
        var ex = Assert.Throws<InvalidOperationException>(() => DataMigrations.Run(data, [new Step(0, 1), new Step(2, 3)], currentVersion: 3));

        Assert.Contains("no migration from version 1", ex.Message, StringComparison.Ordinal);
        Assert.Empty(data.Applied);
        Assert.Equal(0, data.Version);
    }

    [Fact]
    public void Step_that_does_not_advance_is_rejected()
    {
        var data = new FakeData();
        _ = Assert.Throws<InvalidOperationException>(() => DataMigrations.Run(data, [new Step(0, 1), new Step(1, 0)], currentVersion: 1));
        _ = Assert.Throws<InvalidOperationException>(() => DataMigrations.Run(data, [new Step(1, 1)], currentVersion: 1));
        Assert.Empty(data.Applied);
    }

    [Fact]
    public void Two_steps_from_one_version_are_rejected()
    {
        var data = new FakeData();
        var ex = Assert.Throws<InvalidOperationException>(() => DataMigrations.Run(data, [new Step(0, 1), new Step(0, 2)], currentVersion: 2));
        Assert.Contains("two migrations start at version 0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Step_past_the_current_version_is_rejected()
    {
        var data = new FakeData();
        _ = Assert.Throws<InvalidOperationException>(() => DataMigrations.Run(data, [new Step(0, 2)], currentVersion: 1));
        Assert.Empty(data.Applied);
    }

    [Fact]
    public void Data_newer_than_the_build_is_rejected()
    {
        var data = new FakeData { Version = 5 };
        _ = Assert.Throws<InvalidOperationException>(() => DataMigrations.Run(data, [new Step(0, 1)], currentVersion: 1));
        Assert.Equal(5, data.Version);
    }

    [Fact]
    public void Failing_step_leaves_the_version_at_the_last_completed_step()
    {
        var data = new FakeData();
        var failing = new FailingStep();
        _ = Assert.Throws<InvalidOperationException>(() => DataMigrations.Run(data, [new Step(0, 1), failing], currentVersion: 2));

        Assert.Equal(["0->1"], data.Applied);
        Assert.Equal(1, data.Version);
    }

    private sealed class FailingStep : IDataMigration<FakeData>
    {
        public int From => 1;
        public int To => 2;
        public void Apply(FakeData data) => throw new InvalidOperationException("boom");
    }
}
