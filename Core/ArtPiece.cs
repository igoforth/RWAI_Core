namespace AICore;

// What an art description job knows of the artwork, in the game's language: the thing's label (a large sculpture, a
// double bed), its material and quality labels, the record of the event its image depicts, null when the image tells
// none, its artist, null when the game names no maker, and the one who lies in it when the piece is a sarcophagus's
// plate, null otherwise. The game's own title and description travel beside it on the job; those set the scene, this
// holds the facts.
public sealed record ArtPiece(string Kind, string? Material, string? Quality, ArtTale? Tale, ArtAuthor? Author = null, ArtDeceased? Deceased = null);

// The event an artwork depicts as the game recorded it: What is the game's own phrase for it ("Vas getting
// hypothermia"), When the date in the game's calendar words, Where the room, settlement and biome it happened in.
public sealed record ArtTale(string What, string? When, string? Where, IReadOnlyList<ArtPerson> People);

// One person or animal in the event: the name (an animal without one by its kind), gender, kind and faction labels.
public sealed record ArtPerson(string Name, string? Gender, string? Kind, string? Faction);

// Who made the artwork: the name the game shows under it, and the maker's card (PawnCard, the parts in the current
// language) when the maker is a person with a story, else null.
public sealed record ArtAuthor(string Name, string? Card);

// The one who lies in a sarcophagus whose plate the artwork is: the name, the date of death in the game's calendar
// words, and the dead person's card (PawnCard, the parts in the current language) when they have a story, else null.
public sealed record ArtDeceased(string Name, string? Died, string? Card);
