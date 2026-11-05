using AICore.Providers;

namespace AICore.Jobs;

// describe_art: a new title and the lore of one artwork. The prompt lays out the artwork first (what kind of piece it
// is, its material and quality, the game's own title and description of the image), then its artist when the game
// names one, then who lies in it when the piece is the plate of a sarcophagus, then the record of the event it depicts
// when the game drew its image from one, and the task last. It carries no examples and no setting primer: a small
// model echoes any setting text it is given and copies a worked example. A title the game keeps showing is kept: the
// task asks for it as given, the reply's title is the game's, and the lore keeps calling the piece by it.
public sealed class ArtBuilder : IJobBuilder
{
    public const string RequestName = "describe_art";

    // a description cut by the cap keeps its whole sentences when at least this much survives
    public const int MinKeptChars = 200;

    // a CJK character is often one token or more; the budget covers the cap in any script with room for the title
    public const int Tokens = 1000;

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var art = (Job.ArtDescription)job;
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.Storyteller), Prompt(art), FixedShapes.Art, context.Language, Sampling.Factual, Tokens, StructuredRequest.DefaultTimeout);
    }

    // The artwork, its artist when the game names one, who lies in it when it is a sarcophagus's plate, the record of
    // its event when the image tells one, then the task.
    public static string Prompt(Job.ArtDescription job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var piece = job.Piece;
        var parts = new List<string>
        {
            Prompts.Text(Prompts.Artworks.Art, JobText.Labelled(Prompts.Artworks.ArtShort, JobText.Fact(piece.Kind), JobText.Fact(piece.Material), JobText.Fact(piece.Quality)), job.Title.Trim(), job.Description.Trim()),
        };
        if (piece.Author is { } author) parts.Add(JobText.Labelled(Prompts.Artworks.ArtAuthor, JobText.Fact(author.Name), JobText.Fact(author.Card)));
        if (piece.Deceased is { } dead) parts.Add(JobText.Labelled(Prompts.Artworks.ArtDeceased, JobText.Fact(dead.Name), JobText.Fact(dead.Died), JobText.Fact(dead.Card)));
        if (piece.Tale is { } tale)
        {
            var people = string.Join("; ", tale.People.Select(Person));
            parts.Add(JobText.Labelled(Prompts.Artworks.ArtTale, JobText.Fact(tale.What), JobText.Fact(tale.When), JobText.Fact(tale.Where), people.Length > 0 ? people : null));
        }
        parts.Add(Task(job));
        return string.Join("\n\n", parts);
    }

    private static string Person(ArtPerson person)
    {
        var details = JobText.Series(new[] { person.Gender, person.Kind, person.Faction }.Select(JobText.Fact).Where(d => d is not null)!);
        return details is null ? person.Name.Trim() : $"{person.Name.Trim()} ({details})";
    }

    // The task: a new title or the kept one, with or without the record, then the artist's part and the deceased's part
    // when there are ones.
    private static string Task(Job.ArtDescription job)
    {
        var told = job.Piece.Tale is not null;
        var key = job.KeepTitle
            ? told ? Prompts.Artworks.ArtTaskNamedTale : Prompts.Artworks.ArtTaskNamed
            : told ? Prompts.Artworks.ArtTaskTale : Prompts.Artworks.ArtTask;
        var text = Prompts.Text(key);
        if (job.Piece.Author is not null) text += "\n" + Prompts.Text(Prompts.Artworks.ArtTaskArtist);
        if (job.Piece.Deceased is not null) text += "\n" + Prompts.Text(Prompts.Artworks.ArtTaskDeceased);
        return text;
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        var art = (Job.ArtDescription)job;
        var (title, description) = ParseReply(reply);
        if (art.KeepTitle) return new JobResult.ArtDescription(art.ThingHash, art.Title.Trim(), description);
        return new JobResult.ArtDescription(art.ThingHash, title, JobText.Renamed(description, art.Title.Trim(), title));
    }

    // The title and the description, the description cut back to its whole sentences when the cap cut it.
    public static (string Title, string Description) ParseReply(string reply)
    {
        var data = JobText.Reply(reply, RequestName);
        var title = JobText.Text(data, "title", FixedShapes.MaxTitleChars, null, RequestName);
        var description = JobText.Text(data, "description", FixedShapes.MaxArtDescriptionChars, MinKeptChars, RequestName);
        return (title, description);
    }
}
