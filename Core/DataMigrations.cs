namespace AICore;

// A store whose layout carries a version number, so DataMigrations can bring it up to date.
public interface IVersionedData
{
    int Version { get; set; }
}

// One step from a known layout version to the next.
#pragma warning disable CA1716 // To is a Visual Basic keyword; nothing implements this from another language
public interface IDataMigration<in TData>
    where TData : IVersionedData
{
    int From { get; }

    int To { get; }

    void Apply(TData data);
}
#pragma warning restore CA1716

public static class DataMigrations
{
    // Walks the data from its stored version to currentVersion one step at a time, bumping the version after each
    // step, and returns the steps it applied. The chain is validated before anything runs: a step that does not
    // advance, two steps from the same version, a version with no step, a step past currentVersion, or data newer
    // than currentVersion is an error and leaves the data untouched.
    public static IReadOnlyList<IDataMigration<TData>> Run<TData>(
        TData data,
        IReadOnlyCollection<IDataMigration<TData>> migrations,
        int currentVersion)
        where TData : IVersionedData
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(migrations);

        var chain = Chain(data.Version, migrations, currentVersion);
        foreach (var step in chain)
        {
            step.Apply(data);
            data.Version = step.To;
        }
        return chain;
    }

    private static List<IDataMigration<TData>> Chain<TData>(
        int from,
        IReadOnlyCollection<IDataMigration<TData>> migrations,
        int currentVersion)
        where TData : IVersionedData
    {
        if (from > currentVersion)
            throw new InvalidOperationException($"data is at version {from}, newer than this build's {currentVersion}");

        var byFrom = new Dictionary<int, IDataMigration<TData>>();
        foreach (var step in migrations)
        {
            if (step.To <= step.From)
                throw new InvalidOperationException($"migration {step.From} -> {step.To} does not advance the version");
            if (!byFrom.TryAdd(step.From, step))
                throw new InvalidOperationException($"two migrations start at version {step.From}");
        }

        var chain = new List<IDataMigration<TData>>();
        var version = from;
        while (version < currentVersion)
        {
            if (!byFrom.TryGetValue(version, out var step))
                throw new InvalidOperationException($"no migration from version {version} towards {currentVersion}");
            if (step.To > currentVersion)
                throw new InvalidOperationException($"migration {step.From} -> {step.To} goes past version {currentVersion}");
            chain.Add(step);
            version = step.To;
        }
        return chain;
    }
}
