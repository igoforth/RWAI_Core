using AICore.Jobs;
using AICore.Conversations;
using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Tests;

// The synthetic consolidation window the golden fixtures under Fixtures/Jobs/consolidate were captured from: Ana (7)
// lives through a raid with Bo, Cy and Dee, one event of every payload kind among them, with an earlier note already
// scored and remembered, her stored parts, and a second memory row written through the rebuild's since seq. The
// Python builder read the same file (written by WriteFixture) once to capture the prompt, the schema and the grammar.
internal static class ConsolidationFixture
{
    public const int Ana = 7;
    public const int Bo = 8;
    public const int Cy = 9;
    public const int Dee = 10;
    public const string Timeline = "T";
    public const long NowTick = 190_000;

    public static readonly PawnFacts Facts = new("Ana", 31, "female", ["Brawler", "Kind"], 62);

    public static IReadOnlyDictionary<string, string> Names { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["pawn:7"] = "Ana",
        ["colony"] = "The Kinship",
    };

    private static readonly PawnRef AnaRef = new(Ana, "Ana", "female");
    private static readonly PawnRef BoRef = new(Bo, "Bo", "male");
    private static readonly PawnRef CyRef = new(Cy, "Cy");
    private static readonly PawnRef DeeRef = new(Dee, "Dee", "female");
    private static readonly PawnRef Gex = new(100, "Gex", "male");
    private static readonly PawnRef Mol = new(101, "Mol");

    // The seqs that bound the windows: the earlier note (the first run's watermark), the downing (the rebuild window's
    // since seq) and the last event.
    public sealed record Seqs(long Note, long Downed, long Last);

    public static Seqs Write(RawLedger w)
    {
        w.Timeline(Timeline);
        var note = w.Event(Timeline, 500, new EventPayload.Note("the old well collapsed"), [(Ana, PawnRole.Subject)], 6);
        _ = w.State(Timeline, PawnMemoryState.Kind, PawnMemoryState.Key(Ana),
            new PawnMemoryState("⟦pawn:7|Ana⟧ misses the old well of ⟦colony|New Tribe⟧.", note, 600, 1, SupportedLanguage.English).ToJson());
        _ = w.Salience(Timeline, Ana, note, 8, "the well was home", MemoryDecay.Lasting, MemoryOpenness.Close);
        _ = w.State(Timeline, PawnOrigin.Kind, PawnOrigin.Key(Ana),
            new PawnOrigin("Born on a rimworld farm, ⟦pawn:7|Ana⟧ learned to fight before she learned to read. She came to ⟦colony|New Tribe⟧ with the first ship.", "Farm child.", "Fighter.", Tick: 100).ToJson());
        _ = w.State(Timeline, Persona.Kind, Persona.Key(Ana),
            new Persona("fierce", "blunt", "hopeful", new([new("a quiet winter", MemoryOpenness.Open), new("⟦pawn:8|Bo⟧'s respect", MemoryOpenness.Close)]),
                new([new("losing the well again"), new("fire")]), new("sharpens her knife at dusk"), "She let the well fall.", Tick: 120).ToJson());
        _ = w.State(Timeline, PawnSaga.Kind, PawnSaga.Key(Ana), new PawnSaga([new SagaEntry(400, "⟦pawn:7|Ana⟧ dug the first well.", note)], Tick: 450).ToJson());
        _ = w.State(Timeline, ProfileRow.Kind, ProfileRow.Key(Ana), new ProfileRow("Keep her away from the stills.", ProfileSource.Player, 460).ToJson());

        _ = w.Event(Timeline, 120_000, new EventPayload.Letter("ThreatBig", "Raid", "Pirates are coming from the east.", "Pirates"), [(Ana, PawnRole.Witness), (Bo, PawnRole.Witness)], 7);
        _ = w.Event(Timeline, 120_100, new EventPayload.Incident("RaidEnemy", "raid", "ThreatBig", "Pirates", 1200, null, null), [(Ana, PawnRole.Witness), (Bo, PawnRole.Witness), (Cy, PawnRole.Witness)], 8);
        _ = w.Event(Timeline, 121_000, new EventPayload.Note("stubbed a toe on the gate"), [(Ana, PawnRole.Subject)], 1);
        _ = w.Event(Timeline, 122_000, new EventPayload.Death(Gex, "raider", "gunshot", AnaRef), [(Ana, PawnRole.Doer), (100, PawnRole.Victim)], 6);
        var downed = w.Event(Timeline, 122_500, new EventPayload.Downed(BoRef, "colonist", "gunshot", Mol), [(Ana, PawnRole.Witness), (Bo, PawnRole.Victim), (101, PawnRole.Doer)], 7);
        _ = w.Event(Timeline, 123_000, new EventPayload.MentalState(CyRef, "Tantrum", "tantrum", "saw a friend fall", null), [(Ana, PawnRole.Heard), (Cy, PawnRole.Subject)], 4);
        _ = w.Event(Timeline, 124_000, new EventPayload.Tale("SocialFight", "social fight", [CyRef, DeeRef], ["INITIATOR", "RECIPIENT"]), [(Ana, PawnRole.Witness), (Cy, PawnRole.Doer), (Dee, PawnRole.Victim)], 3);
        _ = w.Event(Timeline, 125_000, new EventPayload.Interaction("KindWords", "kind words", BoRef, AnaRef, ["Unheard"]), [(Ana, PawnRole.Subject), (Bo, PawnRole.Doer)], 3);
        _ = w.Event(Timeline, 125_100, new EventPayload.Thought(AnaRef, "ColonistDowned", "Colonist downed", -6, BoRef), [(Ana, PawnRole.Subject)], 3);
        _ = w.Event(Timeline, 126_000, new EventPayload.Message("Harvest", "Ana harvested the last of the corn."), [(Ana, PawnRole.Subject)], 2);
        _ = w.Event(Timeline, 126_500, new EventPayload.Note("tripped over the dog"), [(Ana, PawnRole.Subject)], 1);
        _ = w.Event(Timeline, 127_000, new EventPayload.CarriedOff(DeeRef, "colonist", Mol, "Pirates"), [(Ana, PawnRole.Witness), (Dee, PawnRole.Victim), (101, PawnRole.Doer)], 8);
        _ = w.Event(Timeline, 128_000, new EventPayload.Conversation("interaction", "Chitchat", 5, 127_900, BoRef, [BoRef, AnaRef], null, "the kitchen",
            [new(0, "⟦pawn:7|Ana⟧, you held the gate."), new(1, "Barely."), new(1, "I nearly ran.", true)], [new(1, 0, "kind_words", 8)], "none", "⟦pawn:7|Ana⟧ at the gate"),
            [(Ana, PawnRole.Subject), (Bo, PawnRole.Subject)], 2);
        var last = w.Event(Timeline, 129_000, new EventPayload.ArtDescribed("Sculpture1", "Weight of Dawn"), [(Ana, PawnRole.Doer)], 1);
        _ = w.Event(Timeline, 129_500, new EventPayload.Note("Cy alone"), [(Cy, PawnRole.Subject)], 5);

        // scores an earlier run wrote inside the window, and the memory the rebuild wrote through its first window
        _ = w.Salience(Timeline, Ana, downed, 7, "⟦pawn:8|Bo⟧ fell beside her", MemoryDecay.Lasting, MemoryOpenness.Open);
        _ = w.Salience(Timeline, Ana, downed + 3, 5, "a kind word in the ruins", MemoryDecay.Ordinary);
        _ = w.State(Timeline, PawnMemoryState.Kind, PawnMemoryState.Key(Ana),
            new PawnMemoryState("⟦pawn:7|Ana⟧ fought at the gate of ⟦colony|New Tribe⟧ and saw ⟦pawn:8|Bo⟧ fall.", downed, 123_000, 5, SupportedLanguage.English).ToJson());
        return new Seqs(note, downed, last);
    }

    // The window a lull consolidates: everything after the first run's watermark, cut to twelve of fourteen.
    public static Job.Consolidation WindowJob(Seqs seqs) =>
        new(Ana, seqs.Note, seqs.Last, 12, NowTick, Facts);

    // One window of a rebuild: from the downing on, anchored only on what the run wrote through it.
    public static Job.Consolidation RebuildJob(Seqs seqs) =>
        new(Ana, seqs.Downed, seqs.Last, 40, NowTick, Facts, Rebuild: true);
}

// The conversation jobs the golden fixtures under Fixtures/Jobs/converse were captured from, one per case the server's
// schema tests enumerate, built as the mod builds them.
internal static class ConversationFixtures
{
    public static readonly ConversationSpeaker Ada = new(412, "Ada", "female", 34, "Ada, blunt.", "Ada is eating.");
    public static readonly ConversationSpeaker Bo = new(977, "Bo", "male", 29, "Bo, proud.", "Bo is tired.");

    // The current names a job's builder renders with, as the game's directory would hold them: every speaker and the colony.
    public static IReadOnlyDictionary<string, string> Names(Job.Conversation job)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["pawn:412"] = "Ada", ["pawn:977"] = "Bo", ["colony"] = "Oakhollow" };
        foreach (var speaker in job.Speakers) _ = names.TryAdd($"pawn:{speaker.Pawn}", speaker.Name);
        return names;
    }

    public static readonly IReadOnlyList<SideOptions> InsultSides =
    [
        new(1, 0, [new(ConversationThought.Insulted, -15, -5), new(ConversationThought.Slighted, -5, -1)]),
        new(0, 1, [new(ConversationThought.None, 0, 0), new(ConversationThought.Slighted, -3, -1)]),
    ];

    public static readonly IReadOnlyList<TopicOffer> Topics =
    [
        new(1, "a want", "a table where Ada eats beside him"),
        new(0, "shared, 2 days ago", "the raid; Bo carried her inside"),
        new(0, "", "her new knife"),
    ];

    public static readonly IReadOnlyList<string> Talked = ["the leaking roof (2 days ago)", "who ate the last berries (5 days ago)"];

    // An insult between Ada (initiator) and Bo with the phase 1 bounds: Bo's view of Ada takes insulted or slighted,
    // Ada's of Bo none or slighted, and the escalations of a quarrel whose fight roll passed.
    public static Job.Conversation Insult(
        IReadOnlyList<SideOptions>? sides = null,
        IReadOnlyList<ConversationEscalation>? escalations = null,
        ConversationEnding? ending = null,
        LineBounds? lines = null,
        IReadOnlyList<ConversationSpeaker>? speakers = null,
        string scene = "Evening. The dining room.",
        IReadOnlyList<string>? talked = null,
        IReadOnlyList<TopicOffer>? topics = null,
        IReadOnlyList<PairImpression>? impressions = null,
        IReadOnlyList<KnowsAsk>? knows = null,
        IReadOnlyList<ConversationListener>? listeners = null,
        string shared = "",
        ConversationAbout? about = null)
    {
        var trigger = new ConversationTrigger("interaction", "Insult", "insult", ConversationTier.B, 5, "Ada insults Bo.", about,
            sides ?? InsultSides, escalations ?? [ConversationEscalation.None, ConversationEscalation.ColdShoulder], ending);
        return new Job.Conversation("insult", trigger, speakers ?? [Ada, Bo], listeners ?? [], scene, shared, lines ?? new LineBounds(2, 8, 360), talked, topics, impressions, knows);
    }

    public static Job.Conversation Sideless() => Insult(sides: [], escalations: [ConversationEscalation.None]);

    public static Job.Conversation Monologue() => Insult(sides: [], escalations: [ConversationEscalation.None], speakers: [Ada], lines: new LineBounds(1, 2, 160));

    public static Job.Conversation Rolled() => Insult(sides: [], escalations: [ConversationEscalation.None], ending: ConversationEnding.ProposalRejected);

    public static Job.Conversation Fight() => Insult(escalations: [ConversationEscalation.SocialFight], ending: ConversationEnding.SocialFight, lines: new LineBounds(2, 8, 540));

    public static Job.Conversation Topical() => Insult(topics: Topics);

    public static Job.Conversation Historied() => Insult(topics: Topics, talked: Talked);

    public static Job.Conversation Knowing() => Insult(knows: [new(0, 1), new(1, 0)],
        impressions: [new(1, 0, "Sharp-tongued, but she fed ⟦colony|New Tribe⟧ through the winter.")]);

    // A few gathered, as the mod sends them (CONVERSATION.md 24): Ada opens; each other speaker's view of her takes none
    // or slighted; no escalation; the budget of the group's size in three to eight lines.
    public static Job.Conversation Group(int count = 4, IReadOnlyList<KnowsAsk>? knows = null)
    {
        string[] names = ["Ada", "Bo", "Cy", "Dee", "Eli"];
        var speakers = names.Take(count).Select((name, i) => new ConversationSpeaker(400 + i, name, i % 2 == 0 ? "female" : "male", 20 + i, $"{name}, easy.", $"{name} is relaxing.")).ToList();
        var sides = Enumerable.Range(1, count - 1).Select(i => new SideOptions(i, 0, [new(ConversationThought.None, 0, 0), new(ConversationThought.Slighted, -3, -1)])).ToList();
        var seed = $"Ada gets a conversation going with {string.Join(", ", names.Skip(1).Take(count - 2))} and {names[count - 1]}.";
        var trigger = new ConversationTrigger("group_chat", "Chitchat", "chitchat", ConversationTier.B, 2, seed, null, sides, [ConversationEscalation.None]);
        return new Job.Conversation("group", trigger, speakers, [], "Evening. The rec room.", "", new LineBounds(3, 8, 300 + 60 * (count - 2)), Knows: knows);
    }

    public static Job.Conversation GroupKnowing() => Group(4, [.. Enumerable.Range(1, 3).SelectMany(i => new KnowsAsk[] { new(0, i), new(i, 0) })]);

    // A remark (CONVERSATION.md 26): Ada, or Ada and Bo, reacting to a death they saw, heard or felt.
    public static Job.Conversation Remark(ConversationAbout? about = null, params PerceivedBy[] perceived)
    {
        var trigger = new ConversationTrigger(ConversationBuilder.RemarkKind, null, "EventRemark", ConversationTier.B, 3, "Cy was killed by a raider (gunshot).", about,
            [], [ConversationEscalation.None], null, perceived);
        var speakers = new[] { Ada, Bo }.Take(perceived.Length).ToList();
        var lines = perceived.Length == 1 ? new LineBounds(1, 2, 160) : new LineBounds(2, 4, 240);
        return new Job.Conversation("remark", trigger, speakers, [], "Evening. The dining room.", "", lines);
    }

    public static ConversationAbout Tombstone { get; } = new(5, "Tombstone", "a drifter.", "female", "an enemy of the colony, of the Filth Slickers",
        ["brought down Ada 2 hours ago", "carried Bo off 1 hour ago"]);

    public static Job.Conversation RemarkPair() => Remark(Tombstone, new PerceivedBy(0, true), new PerceivedBy(1, false));

    public static Job.Conversation Felt() => Remark(new ConversationAbout(5, "Cy", "steady, kind.", "male"), new PerceivedBy(0, false, Felt: true));

    // Every golden case by its fixture folder.
    public static IReadOnlyDictionary<string, Func<Job.Conversation>> Cases { get; } = new Dictionary<string, Func<Job.Conversation>>(StringComparer.Ordinal)
    {
        ["insult"] = () => Insult(),
        ["sideless"] = Sideless,
        ["monologue"] = Monologue,
        ["rolled"] = Rolled,
        ["fight"] = Fight,
        ["historied"] = Historied,
        ["group"] = () => Group(),
        ["knowing"] = Knowing,
        ["group-knowing"] = GroupKnowing,
        ["remark-pair"] = RemarkPair,
        ["felt"] = Felt,
    };
}

// An artwork's facts as AIItems sends them: a sculpture whose image tells a tale.
internal static class TestArt
{
    public static ArtPiece Piece { get; } = new("grand sculpture", "wooden", "masterwork",
        new ArtTale("Ana getting hypothermia", "15th of Septober, 5500", null, [new ArtPerson("Ana Reed", "female", "colonist", "New Arrivals")]));
}

// A book's facts as AIItems sends them: a tome that advances a dark study, with a chance of a break and a lead.
internal static class TestBook
{
    public static BookFacts Facts { get; } = new("tome", "excellent", [], [], ["Void provocation"], null, "2.5%", Quest: true);
}
