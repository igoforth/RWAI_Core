namespace AICore;

// What an art description job knows of the artwork, in the game's language: the thing's label (a large sculpture, a
// double bed), its material and quality labels, and the record of the event its image depicts, null when the image
// tells none. The game's own title and description travel beside it on the job; those set the scene, this holds the
// facts.
public sealed record ArtPiece(string Kind, string? Material, string? Quality, ArtTale? Tale);

// The event an artwork depicts as the game recorded it: What is the game's own phrase for it ("Vas getting
// hypothermia"), When the date in the game's calendar words, Where the room, settlement and biome it happened in.
public sealed record ArtTale(string What, string? When, string? Where, IReadOnlyList<ArtPerson> People);

// One person or animal in the event: the name (an animal without one by its kind), gender, kind and faction labels.
public sealed record ArtPerson(string Name, string? Gender, string? Kind, string? Faction);
