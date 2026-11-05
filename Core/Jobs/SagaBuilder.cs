using System.Globalization;
using System.Text.Json.Nodes;
using AICore.Ledger;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Jobs;

// write_saga: one saga entry for the moment at the job's event, read from the open ledger with the pawn's latest score
// of it and the pawn's events around it, told the way a game master recounts a deed. The prompt holds the pawn's
// facts, origin and persona (its secret left out), the saga so far numbered, the moment with its score reason, the
// events around it and the others in them; once the saga holds its most entries the reply names the one to retire,
// or -1 to let the new moment go.
public sealed class SagaBuilder : IJobBuilder
{
    public const string RequestName = "write_saga";

    // an entry cut by its cap keeps its whole sentences when at least this much survives
    public const int MinKeptChars = 60;

    public const int Tokens = ProfileLimits.MaxSagaEntry + 60;

    // The pawn's events read around the moment, on either side.
    public const int ContextBefore = 4;
    public const int ContextAfter = 2;

    // One event line in the prompt, in characters.
    public const int MaxEventChars = 200;

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var saga = (Job.Saga)job;
        var ledger = context.Ledger ?? throw new InvalidOperationException("a saga entry is written from an open ledger");
        var moment = Moment.Read(ledger, saga.Pawn, saga.EventSeq);
        var retire = Retire(saga);
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(saga, moment, context.Names), Shape(saga.Facts.Name, retire), context.Language, Sampling.Factual, Tokens, StructuredRequest.DefaultTimeout);
    }

    // The saga's event, the pawn's latest score of it and the pawn's events around it.
    public sealed record Moment(StoredEvent Event, SalienceRow? Salience, IReadOnlyList<StoredEvent> Context)
    {
        public static Moment Read(LedgerQuery ledger, int pawn, long eventSeq)
        {
            ArgumentNullException.ThrowIfNull(ledger);
            var events = ledger.EventsBySeq([eventSeq]);
            var found = events.Count > 0 ? events[0] : null;
            if (found is null || found.Pawns.All(p => p.Pawn != pawn))
                throw new InvalidOperationException($"event {eventSeq} is not one of pawn {pawn}'s visible events");
            return new Moment(found, ledger.LatestSalience(pawn, eventSeq), ledger.EventsAround(pawn, eventSeq, ContextBefore, ContextAfter));
        }
    }

    // The indices a full saga may retire, -1 (the new moment itself) first; null while the saga has room.
    public static IReadOnlyList<int>? Retire(Job.Saga job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Entries.Count >= job.MaxEntries ? [-1, .. Enumerable.Range(0, job.Entries.Count)] : null;
    }

    // The entry, opening with the pawn's name, then retire: null while there is room, else one of the indices.
    public static ReplyShape Shape(string name, IReadOnlyList<int>? retire) => ReplyShape.Obj(
        ("text", ReplyShape.Named(name, ProfileLimits.MaxSagaEntry)),
        ("retire", retire is null ? ReplyShape.Null : ReplyShape.Choice(retire)));

    public static string Prompt(Job.Saga job, Moment moment, IReadOnlyDictionary<string, string>? names)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(moment);
        var facts = job.Facts;
        var name = facts.Name;
        var retire = Retire(job);
        var line = Clip(Grounding.DescribeEvent(moment.Event, job.Pawn, moment.Salience, names).StripPrefix("- "));
        if (moment.Salience is { Reason: { Length: > 0 } reason }) line = Prompts.Text(Prompts.Storytelling.MomentReason, line, JobText.Render(reason, names));
        var context = string.Join('\n', moment.Context.Select(e => Clip(Grounding.DescribeEvent(e, job.Pawn, names: names))));
        return Prompts.Text(Prompts.Storytelling.Saga,
            name,
            facts.Age,
            JobText.Gender(facts.Gender),
            JobText.Traits(facts.Traits),
            job.Background.Trim(),
            DescribePersona(job.Character),
            Entries(job),
            line,
            context.Length > 0 ? context : "-",
            Grounding.DescribePeople([moment.Event, .. moment.Context], job.Pawn),
            retire is null ? Prompts.Text(Prompts.Storytelling.SagaRoom) : Prompts.Text(Prompts.Storytelling.SagaFull, job.MaxEntries, name));
    }

    // The persona as the prompt's line, its secret left out: the secret is for a conversation's topics alone.
    public static string DescribePersona(Persona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);
        return Grounding.DescribePersona(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["temperament"] = persona.Temperament,
            ["speech"] = persona.Speech,
            ["outlook"] = persona.Outlook,
            ["wants"] = Prompts.ListAnd(persona.Wants.Select(p => p.Text)),
            ["fears"] = Prompts.ListAnd(persona.Fears.Select(p => p.Text)),
            ["habit"] = persona.Habit.Text,
        });
    }

    private static string Entries(Job.Saga job)
    {
        var lines = job.Entries.Select((entry, i) => $"[{i.ToString(CultureInfo.InvariantCulture)}] " + Prompts.Text(Prompts.Grounding.Labelled, Grounding.DescribeTick(entry.Tick), entry.Text));
        var text = string.Join('\n', lines);
        return text.Length > 0 ? text : "-";
    }

    private static string Clip(string line) => line.Length <= MaxEventChars ? line : line[..(MaxEventChars - 3)].TrimEnd() + "...";

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        var saga = (Job.Saga)job;
        var (text, retire) = ParseReply(reply, Retire(saga));
        return new JobResult.Saga(saga.Pawn, saga.EventSeq, text, retire);
    }

    // The entry and, when the saga was full, the listed index the reply retires.
    public static (string Text, int? Retire) ParseReply(string reply, IReadOnlyList<int>? retire)
    {
        var data = JobText.Reply(reply, RequestName);
        var text = JobText.Text(data, "text", ProfileLimits.MaxSagaEntry, MinKeptChars, RequestName);
        if (retire is null) return (text, null);
        var chosen = data["retire"] is JsonValue value && value.TryGetValue<int>(out var index) && retire.Contains(index) ? index : (int?)null;
        return chosen is { } kept ? (text, kept) : throw new StructuredReplyException($"reply to {RequestName}: retire {ReplyShape.Json(data["retire"])} is not one of [{string.Join(", ", retire)}]");
    }
}

file static class Strings
{
    public static string StripPrefix(this string text, string prefix) => text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text;
}
