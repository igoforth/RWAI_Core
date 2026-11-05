using AICore.Providers;

namespace AICore.Jobs;

// write_relic_legend: the legend of an ideoligion's relic. The prompt lays out the relic (its own name, the thing it
// is, its material), then the ideoligion that holds it sacred (name, culture, memes, deities) and the ideoligion's own
// description as a block of its own, then the task last. The description is often the player's own writing, so the
// task holds it as canon: the legend keeps every fact it states and names the deities only as the record gives them.
public sealed class RelicBuilder : IJobBuilder
{
    public const string RequestName = "write_relic_legend";

    // a legend cut by the cap keeps its whole sentences when at least this much survives
    public const int MinKeptChars = 150;

    public const int Tokens = 900;

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var relic = (Job.RelicLegend)job;
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(relic), FixedShapes.RelicLegend, context.Language, Sampling.Factual, Tokens, StructuredRequest.DefaultTimeout);
    }

    // The relic, the ideoligion, its own words when it has any, then the task.
    public static string Prompt(Job.RelicLegend job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var (relic, ideo) = (job.Relic, job.Ideo);
        var description = JobText.Fact(ideo.Description);
        var deities = string.Join("; ", ideo.Deities.Select(Deity));
        var parts = new List<string>
        {
            JobText.Labelled(Prompts.Relics.Relic, JobText.Fact(relic.Name), JobText.Fact(relic.Kind), JobText.Fact(relic.Material)),
            JobText.Labelled(Prompts.Relics.RelicIdeo, JobText.Fact(ideo.Name), JobText.Fact(ideo.Culture), JobText.Series(JobText.Labels(ideo.Memes)), deities.Length > 0 ? deities : null),
        };
        if (description is not null) parts.Add(Prompts.Text(Prompts.Relics.RelicScripture, description));
        var task = Prompts.Text(Prompts.Relics.RelicTask);
        if (description is not null) task += "\n" + Prompts.Text(Prompts.Relics.RelicTaskCanon);
        if (ideo.Deities.Count > 0) task += "\n" + Prompts.Text(Prompts.Relics.RelicTaskDeities);
        parts.Add(task);
        return string.Join("\n\n", parts);
    }

    private static string Deity(DeityFacts deity)
    {
        var details = JobText.Series(new[] { deity.Type, deity.Gender }.Select(JobText.Fact).Where(d => d is not null)!);
        return details is null ? deity.Name.Trim() : $"{deity.Name.Trim()} ({details})";
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new JobResult.RelicLegend(((Job.RelicLegend)job).Precept, ParseReply(reply));
    }

    // The legend, cut back to its whole sentences when the cap cut it.
    public static string ParseReply(string reply) =>
        JobText.Text(JobText.Reply(reply, RequestName), "text", FixedShapes.MaxLegendChars, MinKeptChars, RequestName);
}
