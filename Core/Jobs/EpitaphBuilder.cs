using System.Globalization;
using AICore.Ledger;
using AICore.Providers;

namespace AICore.Jobs;

// write_epitaph: the line carved on a dead person's resting place. The prompt lays out who lies there (name, gender,
// age, the date of their death, the grave, then their profile card, already in the job's language), then how they
// died when the open ledger records it (the pawn's own death along the chain, LedgerQuery.DeathOf), and the task last.
public sealed class EpitaphBuilder : IJobBuilder
{
    public const string RequestName = "write_epitaph";

    // one short line; a CJK character is often one token or more
    public const int Tokens = 300;

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var epitaph = (Job.Epitaph)job;
        var death = context.Ledger?.DeathOf(epitaph.Pawn);
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(epitaph, death, context.Names), FixedShapes.Epitaph, context.Language, Sampling.Factual, Tokens, StructuredRequest.DefaultTimeout);
    }

    // Who lies here, how they died when the ledger tells it, then the task.
    public static string Prompt(Job.Epitaph job, StoredEvent? death, IReadOnlyDictionary<string, string>? names)
    {
        ArgumentNullException.ThrowIfNull(job);
        var facts = job.Facts;
        var parts = new List<string>
        {
            JobText.Labelled(Prompts.Epitaphs.Epitaph,
                JobText.Fact(facts.Name),
                JobText.Fact(facts.Gender),
                facts.Age?.ToString(CultureInfo.InvariantCulture),
                JobText.Fact(facts.Died),
                JobText.Fact(facts.RestingPlace),
                JobText.Fact(facts.Card)),
        };
        if (death is not null) parts.Add(Prompts.Text(Prompts.Epitaphs.EpitaphDeath, Grounding.DescribePayload(death, job.Pawn, names)));
        parts.Add(Prompts.Text(Prompts.Epitaphs.EpitaphTask));
        return string.Join("\n\n", parts);
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new JobResult.Epitaph(((Job.Epitaph)job).Pawn, ParseReply(reply));
    }

    // The epitaph as one line of single spaces, held to the cap.
    public static string ParseReply(string reply)
    {
        var data = JobText.Reply(reply, RequestName);
        var text = JobText.Value(data, "text") ?? throw new StructuredReplyException($"reply to {RequestName} has no text");
        return JobText.Cut(JobText.OneLine(text), FixedShapes.MaxEpitaphChars).TrimEnd();
    }
}
