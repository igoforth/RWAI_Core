namespace AICore.Providers;

// The reply shapes that do not vary with the job: an artwork, a book, an epitaph, a relic's legend and a persona.
// Each text opens with a word (CharClass.First) and is bounded so a short or runaway reply never fits.
public static class FixedShapes
{
    public const int MaxTitleChars = 60;
    public const int MinArtDescriptionChars = 80;
    public const int MaxArtDescriptionChars = 600;
    public const int MaxBookDescriptionChars = 500;
    public const int MinEpitaphChars = 20;
    public const int MaxEpitaphChars = 120;
    public const int MinLegendChars = 80;
    public const int MaxLegendChars = 500;
    public const int MaxWordChars = 24;
    public const int MinPhraseChars = 3;
    public const int MaxPhraseChars = 90;

    // One artwork: a new title, then its lore in one paragraph.
    public static ReplyShape Art { get; } = ReplyShape.Obj(
        ("title", ReplyShape.Str(1, MaxTitleChars, CharClass.Text, CharClass.First)),
        ("description", ReplyShape.Str(MinArtDescriptionChars, MaxArtDescriptionChars, CharClass.Text, CharClass.First)));

    // One book: a new title, then the blurb on its cover.
    public static ReplyShape Book { get; } = ReplyShape.Obj(
        ("title", ReplyShape.Str(1, MaxTitleChars, CharClass.Text, CharClass.First)),
        ("description", ReplyShape.Str(MinArtDescriptionChars, MaxBookDescriptionChars, CharClass.Text, CharClass.First)));

    // One epitaph: a single line carved on a resting place.
    public static ReplyShape Epitaph { get; } = ReplyShape.Obj(
        ("text", ReplyShape.Str(MinEpitaphChars, MaxEpitaphChars, CharClass.Text, CharClass.First)));

    // One relic's legend in one paragraph.
    public static ReplyShape RelicLegend { get; } = ReplyShape.Obj(
        ("text", ReplyShape.Str(MinLegendChars, MaxLegendChars, CharClass.Text, CharClass.First)));

    // A phrase with whom the colonist would tell it.
    public static ReplyShape OpenPhrase { get; } = ReplyShape.Obj(
        ("text", ReplyShape.Str(MinPhraseChars, MaxPhraseChars)),
        ("open", ReplyShape.Enum("open", "close", "private")));

    // How a colonist acts and speaks: one word each for temperament, speech and outlook; two or three phrases each for
    // wants and fears and one for a habit, each with its openness; and a secret kept from all but the closest.
    public static ReplyShape Persona { get; } = ReplyShape.Obj(
        ("temperament", Word),
        ("speech", Word),
        ("outlook", Word),
        ("wants", ReplyShape.Arr(OpenPhrase, 2, 3)),
        ("fears", ReplyShape.Arr(OpenPhrase, 2, 3)),
        ("habit", OpenPhrase),
        ("secret", ReplyShape.Str(MinPhraseChars, MaxPhraseChars)));

    private static ReplyShape Word => ReplyShape.Str(1, MaxWordChars, CharClass.Word, CharClass.WordFirst);
}
