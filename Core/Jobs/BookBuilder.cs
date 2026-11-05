using AICore.Providers;

namespace AICore.Jobs;

// describe_book: a new title and the blurb on a book's cover. The prompt lays out the book first (its kind and
// quality, the game's own title and cover text), then what reading it does (the skills, research and dark studies it
// teaches, its reading pleasure, its chance of a mental break, and a lead to a quest when it holds one), and the task
// last. The game's own text is scenery to build on; what reading the book does is the fact the blurb keeps.
public sealed class BookBuilder : IJobBuilder
{
    public const string RequestName = "describe_book";

    // a blurb cut by the cap keeps its whole sentences when at least this much survives
    public const int MinKeptChars = 150;

    public const int Tokens = 900;

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var book = (Job.BookDescription)job;
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(book), FixedShapes.Book, context.Language, Sampling.Factual, Tokens, StructuredRequest.DefaultTimeout);
    }

    // The book, what reading it does when anything applies, then the task.
    public static string Prompt(Job.BookDescription job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var book = job.Book;
        var parts = new List<string> { JobText.Labelled(Prompts.Books.Book, JobText.Fact(book.Kind), JobText.Fact(book.Quality), job.Title.Trim(), job.Description.Trim()) };
        if (Effects(book) is { } done) parts.Add(done);
        parts.Add(Prompts.Text(Prompts.Books.BookTask));
        return string.Join("\n\n", parts);
    }

    // What reading the book does, one fact per line under its heading, or null when nothing applies.
    private static string? Effects(BookFacts book)
    {
        var lines = JobText.Labelled(Prompts.Books.BookEffects,
            JobText.Series(JobText.Labels(book.Skills)),
            JobText.Series(JobText.Labels(book.Research)),
            JobText.Series(JobText.Labels(book.Anomaly)),
            JobText.Fact(book.Joy),
            JobText.Fact(book.MentalBreak)).Split('\n');
        var facts = lines.Skip(1).ToList();
        if (book.Quest) facts.Add(Prompts.Text(Prompts.Books.BookQuest));
        return facts.Count > 0 ? string.Join('\n', facts.Prepend(lines[0])) : null;
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        var book = (Job.BookDescription)job;
        var (title, description) = ParseReply(reply);
        return new JobResult.BookDescription(book.ThingHash, title, JobText.Renamed(description, book.Title.Trim(), title));
    }

    // The title and the blurb, the blurb cut back to its whole sentences when the cap cut it.
    public static (string Title, string Description) ParseReply(string reply)
    {
        var data = JobText.Reply(reply, RequestName);
        var title = JobText.Text(data, "title", FixedShapes.MaxTitleChars, null, RequestName);
        var description = JobText.Text(data, "description", FixedShapes.MaxBookDescriptionChars, MinKeptChars, RequestName);
        return (title, description);
    }
}
