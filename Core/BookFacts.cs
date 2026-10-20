namespace AICore;

// What a book description job knows of the book, in the game's language: the book's kind (novel, textbook,
// schematic, tome, map) and quality labels, and what reading it does: the skills it teaches, the research projects it
// advances (Anomaly's dark studies apart, in Anomaly), the reading pleasure and the chance of a mental break per hour
// as the game formats them, null when the book has none, and whether it holds a lead to a quest. The game's own title
// and cover text travel beside it on the job; those set the tone, this holds the facts.
public sealed record BookFacts(
    string Kind,
    string? Quality,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> Research,
    IReadOnlyList<string> Anomaly,
    string? Joy,
    string? MentalBreak,
    bool Quest);
