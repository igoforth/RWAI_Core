namespace AICore;

// What an epitaph job knows of one who lies in a grave, in the game's language: the full name, gender label, age at
// death, the dead person's card (PawnCard, the parts in the current language), the date of death in the game's calendar
// words and the grave's label. The server reads how they died from the ledger itself.
public sealed record EpitaphFacts(string Name, string? Gender, int? Age, string? Card, string? Died, string RestingPlace);

// A relic as its ideoligion names it: the relic's own name, the thing's label and its material's.
public sealed record RelicFacts(string Name, string Kind, string? Material);

// The ideoligion a relic belongs to, as the player sees it: its name, culture, meme labels, deities and description,
// which the player often wrote and the legend must keep to.
public sealed record IdeoFacts(string Name, string? Culture, IReadOnlyList<string> Memes, IReadOnlyList<DeityFacts> Deities, string? Description);

// One deity of an ideoligion: the name, what it is god of as the game words it, and its gender label.
public sealed record DeityFacts(string Name, string? Type, string? Gender);
