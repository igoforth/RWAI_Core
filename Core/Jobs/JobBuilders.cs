using AICore.Providers;

namespace AICore.Jobs;

// The builder for each job kind, registered on the runner's table.
public static class JobBuilders
{
    public static void Register(IDictionary<Type, IJobBuilder> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        table[typeof(Job.Consolidation)] = new ConsolidationBuilder();
        table[typeof(Job.Conversation)] = new ConversationBuilder();
    }
}
