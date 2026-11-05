using AICore.Providers;

namespace AICore.Jobs;

// The builder for every job kind, one line each, filled into the runner's table by the host.
public static class JobBuilders
{
    public static void Register(IDictionary<Type, IJobBuilder> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        table[typeof(Job.ArtDescription)] = new ArtBuilder();
        table[typeof(Job.BookDescription)] = new BookBuilder();
        table[typeof(Job.Epitaph)] = new EpitaphBuilder();
        table[typeof(Job.RelicLegend)] = new RelicBuilder();
        table[typeof(Job.Origin)] = new OriginBuilder();
        table[typeof(Job.OriginSplit)] = new SplitBuilder();
        table[typeof(Job.Persona)] = new PersonaBuilder();
        table[typeof(Job.Saga)] = new SagaBuilder();
        table[typeof(Job.Translation)] = new TranslationBuilder();
        table[typeof(Job.Consolidation)] = new ConsolidationBuilder();
        table[typeof(Job.Conversation)] = new ConversationBuilder();
    }
}
