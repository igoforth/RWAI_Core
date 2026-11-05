using AICore.Profiles;
using AICore.Providers;

namespace AICore.Jobs;

// write_origin: the pawn's life before the colony as one paragraph woven from the pre-colony part of its draft, free
// to add what the facts leave open. The encounter is the last input, and the scope then leads to that first meeting
// and closes with it; a pawn born in the colony keeps its birth origin, which needs none, and a pawn the colony made
// closes with its making, after the record of where and how that was when there is one. The reply opens with the
// pawn's name, which keeps it in the third person.
public sealed class OriginBuilder : IJobBuilder
{
    public const string RequestName = "write_origin";

    // a text cut by its cap keeps its whole sentences when at least this much survives
    public const int MinKeptChars = 200;

    // about one token a character, so a reply in any script ends inside the grammar's cap rather than at the token limit
    public const int Tokens = ProfileLimits.MaxOrigin + 100;

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var origin = (Job.Origin)job;
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(origin), Shape(origin.Facts.Name), context.Language, Sampling.Factual, Tokens, StructuredRequest.DefaultTimeout);
    }

    // The origin as one paragraph opening with the pawn's name.
    public static ReplyShape Shape(string name) => ReplyShape.Obj(("text", ReplyShape.Named(name, ProfileLimits.MaxOrigin)));

    public static string Prompt(Job.Origin job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var facts = job.Facts;
        var name = facts.Name;
        var draft = job.Draft.Trim();
        var encounter = facts.BornInColony ? null : JobText.Fact(job.Encounter);
        string scope;
        if (job.MadeInColony && !facts.BornInColony)
        {
            if (encounter is not null) draft += "\n\n" + Prompts.Text(Prompts.Storytelling.OriginMadeEncounter, name, encounter);
            scope = Prompts.Text(Prompts.Storytelling.OriginMade, name);
        }
        else if (encounter is not null)
        {
            draft += "\n\n" + Prompts.Text(Prompts.Storytelling.OriginEncounter, name, encounter);
            scope = Prompts.Text(facts.Adult ? Prompts.Storytelling.OriginAdultMet : Prompts.Storytelling.OriginChildMet, name) + " " + Prompts.Text(Prompts.Storytelling.OriginClose, name);
        }
        else
        {
            scope = Prompts.Text(facts.BornInColony ? Prompts.Storytelling.OriginBirth : facts.Adult ? Prompts.Storytelling.OriginAdult : Prompts.Storytelling.OriginChild, name);
        }
        return Prompts.Text(Prompts.Storytelling.Origin, name, facts.Age, JobText.Gender(facts.Gender), JobText.Traits(facts.Traits), draft, scope);
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        return new JobResult.Origin(((Job.Origin)job).Pawn, ParseReply(reply));
    }

    public static string ParseReply(string reply) =>
        JobText.Text(JobText.Reply(reply, RequestName), "text", ProfileLimits.MaxOrigin, MinKeptChars, RequestName);
}
