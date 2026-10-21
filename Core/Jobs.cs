namespace AICore;

// The job contract shared with AIServer; the Python side mirrors it in jobs.py.

public enum SupportedLanguage
{
    Arabic,
    ChineseSimplified,
    ChineseTraditional,
    Czech,
    Danish,
    Dutch,
    English,
    Estonian,
    Finnish,
    French,
    German,
    Hungarian,
    Italian,
    Japanese,
    Korean,
    Norwegian,
    Polish,
    Portuguese,
    PortugueseBrazilian,
    Romanian,
    Russian,
    Slovak,
    Spanish,
    SpanishLatin,
    Swedish,
    Turkish,
    Ukrainian,
}

// The UI language every job carries. The host installs how it is read (the mod reads the game's active language)
// and refreshes it on its own thread so a patch never reads it mid-change; until then, and in tests, it is English.
public static class UpdateLanguage
{
    private static Func<SupportedLanguage> reader = static () => SupportedLanguage.English;
    private static SupportedLanguage? active;

    public static SupportedLanguage ActiveLanguage => active ??= reader();

    public static void Install(Func<SupportedLanguage> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        reader = read;
        active = null;
    }

    public static void Refresh() => active = reader();
}

// A closed set of job kinds: each case is one RPC method on the server. Adding a kind means adding a
// case here and in JobResult, and one arm in JsonRpcTransport.SendAsync.
public abstract record Job
{
    // Title and Description are the game's own for the artwork's image, without rich-text tags; Piece holds its facts.
    // KeepTitle marks a title the game keeps showing (a unique weapon's name, a styled thing's): the answer keeps it
    // and its description calls the piece by it.
    public sealed record ArtDescription(int ThingHash, ArtPiece Piece, string Title, string Description, bool KeepTitle = false) : Job;

    // Title and Description are the game's own for the book (its title and cover text), without rich-text tags; Book
    // holds what reading it does. The answer is a new title and cover text.
    public sealed record BookDescription(int ThingHash, BookFacts Book, string Title, string Description) : Job;

    // Write the one line carved on the grave of the one who lies in it (Facts). The server reads how they died from the
    // ledger (the pawn's latest Death event along Chain) when LedgerPath is given; Names maps the placeholder keys of
    // what it reads to their current names. Pawn is the dead pawn's thingIDNumber, echoed back.
    public sealed record Epitaph(int Pawn, EpitaphFacts Facts, string? LedgerPath = null, Ledger.TimelineChain? Chain = null, IReadOnlyDictionary<string, string>? Names = null) : Job;

    // Tell the legend of a relic as the faithful of its ideoligion tell it. Precept is the relic precept's ID, echoed
    // back.
    public sealed record RelicLegend(int Precept, RelicFacts Relic, IdeoFacts Ideo) : Job;

    // Sort what one pawn perceived since its last consolidation. The server reads the events itself from the ledger
    // file (read-only, through the chain), so the job carries where to look and who the pawn is, never event bodies:
    // the window is the pawn's events with SinceSeq < seq <= ThroughSeq, at most MaxEvents of them, most severe first
    // when there are more. NowTick dates the pawn's top memories for the anchors. Rebuild marks one window of a run
    // that re-sorts the pawn's history from the start: its anchors are only what the run wrote through SinceSeq (the
    // memory row written through exactly that seq and the scores of events up to it), so the earlier run's memory
    // and scores never anchor the new ones. Names maps the placeholder keys of the rows the server reads (the pawn's
    // state rows and score reasons) to their current names (NameTokens); null sends none, and the server renders
    // each placeholder with the name it stored.
    public sealed record Consolidation(
        string LedgerPath,
        Ledger.TimelineChain Chain,
        int Pawn,
        long SinceSeq,
        long ThroughSeq,
        int MaxEvents,
        long NowTick,
        PawnFacts Facts,
        bool Rebuild = false,
        IReadOnlyDictionary<string, string>? Names = null) : Job;

    // Weave the pawn's life before the colony into one paragraph from Draft, the pre-colony part of its draft
    // (PawnDraft.RenderOrigin), closing with where and how the player first met the pawn when Encounter (its
    // encounter row rendered, PawnEncounter.Render) is given. MadeInColony says the colony made the pawn (built,
    // printed or grown there; ColonyBeginning.Made), so the origin tells its making instead of a first meeting. Pawn is
    // the mod's own correlation and does not travel.
    public sealed record Origin(int Pawn, ProfileFacts Facts, string Draft, string? Encounter = null, bool MadeInColony = false) : Job;

    // Retell the stored origin paragraph (Text) as the Bio tab's childhood and adulthood texts, and judge whom the pawn
    // would tell each of its sentences (TopicText.Sentences of Text, sent numbered); runs after Origin and again
    // whenever the origin changes.
    public sealed record OriginSplit(int Pawn, ProfileFacts Facts, string Text) : Job;

    // Invent how the pawn acts and speaks, seeded by its origin paragraph (Background) and traits; runs after the split.
    // The reply judges whom the pawn would tell each want and fear and its habit.
    public sealed record Persona(int Pawn, ProfileFacts Facts, string Background) : Job;

    // Write one saga entry for an event the pawn would tell its grandchildren about. The server reads the event and
    // the events around it from the ledger, as a consolidation does. Background is the origin, Character the persona
    // (its secret never travels: only a conversation's topics carry it);
    // Entries are the saga as it stands, oldest first, and once it holds MaxEntries the reply names one to retire.
    // Background, Character and Entries travel rendered with the current names; Names maps the placeholder keys of
    // what the server reads itself (the event's score reason) to their current names.
    public sealed record Saga(
        string LedgerPath,
        Ledger.TimelineChain Chain,
        int Pawn,
        long EventSeq,
        long NowTick,
        ProfileFacts Facts,
        string Background,
        Profiles.Persona Character,
        IReadOnlyList<Profiles.SagaEntry> Entries,
        int MaxEntries,
        IReadOnlyDictionary<string, string>? Names = null) : Job;

    // Write one pawn's stored texts (Texts, each with its name placeholders, PawnTranslation) again in the job's
    // language: the same facts, details and names, each under its key. Name is the pawn's for the prompt; Names maps
    // the placeholder keys the texts hold to their current names, which the server shows the model and checks the
    // reply keeps. Pawn is the mod's own correlation and does not travel.
    public sealed record Translation(int Pawn, string Name, IReadOnlyList<Profiles.TranslationText> Texts, IReadOnlyDictionary<string, string>? Names = null) : Job;

    // One exchange between pawns (CONVERSATION.md 4): the trigger with the effects it offers, the voiced speakers'
    // cards and situations, who else hears it, the scene and the shared recent events, and how many lines to write.
    // Talked is what the pair already talked about, newest first, each a gist (or the talk's kind) with how long ago;
    // Topics what each speaker might bring up (CONVERSATION.md 16). Impressions are how one speaker sees another as
    // past talks wrote it, and Knows the ordered pairs whose knowledge the reply writes (pair knowledge,
    // CONVERSATION.md 25). Names are the names the request holds (speakers, listeners, the colony), which the mod
    // tokenizes the reply's lines and gist against on store; the server does not need them. Key is the mod's own
    // correlation and does not travel.
    public sealed record Conversation(
        string Key,
        AICore.Conversations.ConversationTrigger Trigger,
        IReadOnlyList<AICore.Conversations.ConversationSpeaker> Speakers,
        IReadOnlyList<AICore.Conversations.ConversationListener> Listeners,
        string Scene,
        string Shared,
        AICore.Conversations.LineBounds Lines,
        IReadOnlyList<Profiles.NamedText> Names,
        IReadOnlyList<string>? Talked = null,
        IReadOnlyList<AICore.Conversations.TopicOffer>? Topics = null,
        IReadOnlyList<AICore.Conversations.PairImpression>? Impressions = null,
        IReadOnlyList<AICore.Conversations.KnowsAsk>? Knows = null) : Job;
}

public abstract record JobResult
{
    public sealed record ArtDescription(int ThingHash, string Title, string Description) : JobResult;

    public sealed record BookDescription(int ThingHash, string Title, string Description) : JobResult;

    // The epitaph's one line, names written out.
    public sealed record Epitaph(int Pawn, string Text) : JobResult;

    public sealed record RelicLegend(int Precept, string Text) : JobResult;

    // One score per event the server sorted, and the pawn's condensed memory as of ThroughSeq.
    public sealed record Consolidation(int Pawn, long ThroughSeq, IReadOnlyList<ScoredEvent> Events, string Memory) : JobResult;

    // The origin paragraph.
    public sealed record Origin(int Pawn, string Text) : JobResult;

    // The Bio tab's two texts; Adulthood is null for a pawn that is not an adult. Openness holds one word per sentence
    // the job sent, in order, or is null when the reply carried none or not exactly that many.
    public sealed record OriginSplit(int Pawn, string Childhood, string? Adulthood, IReadOnlyList<Ledger.MemoryOpenness>? Openness = null) : JobResult;

    public sealed record Persona(int Pawn, Profiles.Persona Value) : JobResult;

    // Text is the new entry; Retire is null while the saga had room, else the index of the sent entry to drop or -1
    // to drop the new one. The mod enforces both whatever the server sent (SagaRules.Merge).
    public sealed record Saga(int Pawn, long EventSeq, string Text, int? Retire) : JobResult;

    // Each sent text's key with its text in the job's language, its names written out (the mod stores it with them
    // replaced by placeholders again).
    public sealed record Translation(int Pawn, IReadOnlyDictionary<string, string> Texts) : JobResult;

    // The exchange as written: the lines (speaker indexes into the request's speakers), the sides' thoughts and
    // opinions, the escalation chosen and an optional note, then the topics the lines touched (indices into the
    // request's Topics) and the gist, what they spoke of in a short phrase, and what each asked pair learned. The mod
    // checks every part against what the request offered (ConversationEffects) before anything applies.
    public sealed record Conversation(
        string Key,
        IReadOnlyList<Ledger.ConversationLine> Lines,
        IReadOnlyList<Ledger.ConversationSide> Sides,
        string Escalation,
        string? Note,
        IReadOnlyList<int>? Used = null,
        string? Gist = null,
        IReadOnlyList<AICore.Conversations.KnowsLearned>? Knows = null) : JobResult;
}

// Who the pawn is, as plain facts the prompt states; numbers are inputs to the model, not verdicts.
public sealed record PawnFacts(string Name, int Age, string? Gender, IReadOnlyList<string> Traits, int Mood);

// Who the pawn is for the profile jobs: the consolidation's facts without the mood, plus whether it has an adulthood
// backstory and whether it was born in the colony.
public sealed record ProfileFacts(string Name, int Age, string? Gender, IReadOnlyList<string> Traits, bool Adult, bool BornInColony);

// The model's verdict on one event for one pawn: 0 to 10, a decay class by its wire name, a one-clause reason, and
// whom the pawn would tell it (MemoryOpenness by its wire name; null from a server that does not judge it).
public sealed record ScoredEvent(long Seq, int Score, string Decay, string Reason, string? Openness = null);

public sealed record JobRequest(uint JobId, DateTime Time, SupportedLanguage Language, Job Job);

public sealed record JobResponse(uint JobId, TimeSpan Duration, SupportedLanguage Language, JobResult Result);

// The wire transport between the mod and AIServer. JobClient owns connection state and
// job bookkeeping; implementations only move one request to one response, and may be asked to move
// MaxConcurrentJobs of them at once.
public interface IJobTransport : IAsyncDisposable
{
    bool IsConnected { get; }

    // How many jobs the server answers at once, as its handshake reported it; 1 before the handshake.
    int MaxConcurrentJobs => 1;

    Task ConnectAsync(CancellationToken token);
    Task DisconnectAsync();
    Task<JobResponse> SendAsync(JobRequest request, CancellationToken token);
}
