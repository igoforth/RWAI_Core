using System.Globalization;
using System.Text.Json;
using AICore.Profiles;

namespace AICore.Ledger;

// The ledger's rows as prompt text in the game's language: one line of facts per event, framed by the prompt
// strings of Prompts.Grounding; a pawn's stored parts, top memories and recent events as the anchors block a
// consolidation reads. The game's own labels and texts inside a line are in the language the game recorded them in.
// Event lines are history and keep the names they recorded, except a conversation's quoted lines, which are model
// text stored with placeholders; the state rows and score reasons are model text too, and all three are rendered
// with the names map (placeholder key to current name; a key it lacks reads as the name the placeholder stored).
public static class Grounding
{
    // What a conversation's quoted lines may take of its event line, in characters.
    public const int ConversationLinesChars = 280;

    private static readonly Dictionary<string, PromptKey> TaleRoles = new(StringComparer.Ordinal)
    {
        ["KILLER"] = Prompts.Grounding.TaleKiller,
        ["VICTIM"] = Prompts.Grounding.TaleVictim,
        ["COLONIST"] = Prompts.Grounding.TaleColonist,
        ["ANIMAL"] = Prompts.Grounding.TaleAnimal,
        ["PRISONER"] = Prompts.Grounding.TalePrisoner,
        ["ORGANIZER"] = Prompts.Grounding.TaleOrganizer,
        ["SELLER"] = Prompts.Grounding.TaleSeller,
        ["HUMAN"] = Prompts.Grounding.TaleHuman,
        ["HEALER"] = Prompts.Grounding.TaleHealer,
        ["CORPSE"] = Prompts.Grounding.TaleCorpse,
        ["CHILD"] = Prompts.Grounding.TaleChild,
        ["ATTENDER"] = Prompts.Grounding.TaleAttender,
    };

    // An interaction's outcome, the Sentence_* rule pack the game appended (without the prefix); another one is left out.
    private static readonly Dictionary<string, PromptKey> Outcomes = new(StringComparer.Ordinal)
    {
        ["SocialFightStarted"] = Prompts.Grounding.OutcomeSocialFightStarted,
        ["RomanceAttemptAccepted"] = Prompts.Grounding.OutcomeRomanceAccepted,
        ["RomanceAttemptRejected"] = Prompts.Grounding.OutcomeRomanceRejected,
        ["MarriageProposalAccepted"] = Prompts.Grounding.OutcomeProposalAccepted,
        ["MarriageProposalRejected"] = Prompts.Grounding.OutcomeProposalRejected,
        ["MarriageProposalRejectedBrokeUp"] = Prompts.Grounding.OutcomeProposalBrokeUp,
        ["RecruitAttemptAccepted"] = Prompts.Grounding.OutcomeRecruitAccepted,
        ["RecruitAttemptRejected"] = Prompts.Grounding.OutcomeRecruitRejected,
        ["ConvertIdeoAttemptSuccess"] = Prompts.Grounding.OutcomeConvertSuccess,
        ["ConvertIdeoAttemptFail"] = Prompts.Grounding.OutcomeConvertFail,
        ["ConvertIdeoAttemptFailResentment"] = Prompts.Grounding.OutcomeConvertResentment,
        ["ConvertIdeoAttemptFailSocialFight"] = Prompts.Grounding.OutcomeConvertFight,
    };

    // The conversations' interaction defs and the situations one starts from without a def, by stored word.
    private static readonly Dictionary<string, PromptKey> ConversationDefs = new(StringComparer.Ordinal)
    {
        ["DeepTalk"] = Prompts.Grounding.ConvDeepTalk,
        ["Slight"] = Prompts.Grounding.ConvSlight,
        ["Insult"] = Prompts.Grounding.ConvInsult,
        ["KindWords"] = Prompts.Grounding.ConvKindWords,
        ["Chitchat"] = Prompts.Grounding.ConvChitchat,
        ["RomanceAttempt"] = Prompts.Grounding.ConvRomance,
        ["MarriageProposal"] = Prompts.Grounding.ConvProposal,
        ["Breakup"] = Prompts.Grounding.ConvBreakup,
        ["RecruitAttempt"] = Prompts.Grounding.ConvRecruit,
    };

    private static readonly Dictionary<string, PromptKey> ConversationTriggers = new(StringComparer.Ordinal)
    {
        ["fight_aftermath"] = Prompts.Grounding.ConvFightAftermath,
        ["mental_break"] = Prompts.Grounding.ConvMentalBreak,
    };

    private static readonly Dictionary<string, PromptKey> Escalations = new(StringComparer.Ordinal)
    {
        ["cold_shoulder"] = Prompts.Grounding.ConvColdShoulder,
        ["social_fight"] = Prompts.Grounding.ConvSocialFight,
    };

    // How a conversation's decided ending reads, by the payload's ending word; "void" (it could no longer apply)
    // and unknown words add nothing.
    private static readonly Dictionary<string, PromptKey> ConversationEndings = new(StringComparer.Ordinal)
    {
        ["romance_accepted"] = Prompts.Grounding.OutcomeRomanceAccepted,
        ["romance_rebuffed"] = Prompts.Grounding.OutcomeRomanceRejected,
        ["proposal_accepted"] = Prompts.Grounding.OutcomeProposalAccepted,
        ["proposal_rejected"] = Prompts.Grounding.OutcomeProposalRejected,
        ["proposal_rejected_broke_up"] = Prompts.Grounding.OutcomeProposalBrokeUp,
        ["broke_up"] = Prompts.Grounding.OutcomeBrokeUp,
        ["talked_out"] = Prompts.Grounding.OutcomeTalkedOut,
        ["recruited"] = Prompts.Grounding.OutcomeRecruitAccepted,
        ["resistance_broken"] = Prompts.Grounding.OutcomeResistanceBroken,
        ["resistance_worn"] = Prompts.Grounding.OutcomeResistanceWorn,
    };

    // The colony's day and hour of a tick ("day 4, 14h").
    public static string DescribeTick(long tick)
    {
        var day = tick / GameTime.TicksPerDay + 1;
        var hour = tick % GameTime.TicksPerDay / GameTime.TicksPerHour;
        return Prompts.Text(Prompts.Grounding.EventTime, day, hour.ToString("00", CultureInfo.InvariantCulture));
    }

    // The kind of an event; a kind this build does not know reads as its number.
    public static string DescribeKind(EventKind kind)
    {
        var key = kind switch
        {
            EventKind.Note => Prompts.Grounding.KindNote,
            EventKind.ArtDescribed => Prompts.Grounding.KindArt,
            EventKind.Letter => Prompts.Grounding.KindLetter,
            EventKind.Message => Prompts.Grounding.KindMessage,
            EventKind.Death => Prompts.Grounding.KindDeath,
            EventKind.Downed => Prompts.Grounding.KindDowned,
            EventKind.MentalState => Prompts.Grounding.KindMentalState,
            EventKind.Incident => Prompts.Grounding.KindIncident,
            EventKind.Tale => Prompts.Grounding.KindTale,
            EventKind.Interaction => Prompts.Grounding.KindInteraction,
            EventKind.Thought => Prompts.Grounding.KindThought,
            EventKind.Conversation => Prompts.Grounding.KindConversation,
            EventKind.CarriedOff => Prompts.Grounding.KindCarriedOff,
            _ => (PromptKey?)null,
        };
        return key is { } known ? Prompts.Text(known) : ((int)kind).ToString(CultureInfo.InvariantCulture);
    }

    public static string DescribeDecay(MemoryDecay decay) => Prompts.Text(decay switch
    {
        MemoryDecay.Fleeting => Prompts.Grounding.DecayFleeting,
        MemoryDecay.Ordinary => Prompts.Grounding.DecayOrdinary,
        MemoryDecay.Lasting => Prompts.Grounding.DecayLasting,
        MemoryDecay.Permanent => Prompts.Grounding.DecayPermanent,
        _ => throw new ArgumentOutOfRangeException(nameof(decay), decay, "unknown decay class"),
    });

    private static string DescribeRole(PawnRole role) => Prompts.Text(role switch
    {
        PawnRole.Subject => Prompts.Grounding.RoleSubject,
        PawnRole.Doer => Prompts.Grounding.RoleDoer,
        PawnRole.Victim => Prompts.Grounding.RoleVictim,
        PawnRole.Witness => Prompts.Grounding.RoleWitness,
        PawnRole.Heard => Prompts.Grounding.RoleHeard,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "unknown role"),
    });

    // Who talked, where, how it ended, and at most two lines in quotes; "overheard" for a pawn who did not speak.
    public static string DescribeConversation(EventPayload.Conversation payload, int? pawn = null, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var speakers = payload.Speakers ?? [];
        var who = Prompts.ListAnd(speakers.Select(s => s.Name));
        if (who.Length == 0) who = payload.Initiator.Name;
        var listener = pawn is { } p && speakers.All(s => s.Id != p);
        var what = (payload.Def is { } def && ConversationDefs.TryGetValue(def, out var defKey)) ? Prompts.Text(defKey)
            : ConversationTriggers.TryGetValue(payload.Trigger, out var triggerKey) ? Prompts.Text(triggerKey)
            : payload.Def ?? payload.Trigger;
        string line;
        if (payload.About is { } about)
            line = Prompts.Text(listener ? Prompts.Grounding.ConvOverheardAbout : Prompts.Grounding.ConvTalkedAbout, who, what, about.Name);
        else if (speakers.Count == 1 && !listener)
            line = Prompts.Text(Prompts.Grounding.ConvSpoke, who, what);
        else
            line = Prompts.Text(listener ? Prompts.Grounding.ConvOverheard : Prompts.Grounding.ConvTalked, who, what);
        if (!string.IsNullOrEmpty(payload.Place))
            line = Prompts.Text(Prompts.Grounding.ConvPlace, line, payload.Place.TrimEnd('.', '。'));
        if (payload.Ending is { } ending && ConversationEndings.TryGetValue(ending, out var endingKey))
            line = Prompts.Text(Prompts.Grounding.InteractionOutcome, line, Prompts.Text(endingKey));
        if (Escalations.TryGetValue(payload.Escalation ?? "", out var escalationKey))
            line = Prompts.Text(escalationKey, line);
        var quoted = QuotedLines(payload, pawn);
        if (quoted.Count == 0) return line;
        var cap = ConversationLinesChars / quoted.Count;
        var said = quoted.Select(spoken =>
        {
            var text = Render(spoken.Text, names);
            if (text.Length > cap) text = text[..(cap - 3)].TrimEnd() + "...";
            var speaker = spoken.Speaker < speakers.Count ? speakers[spoken.Speaker].Name : "?";
            return Prompts.Text(spoken.Thought == true ? Prompts.Grounding.ConvThought : Prompts.Grounding.ConvSaid, speaker, text);
        });
        return Prompts.Text(Prompts.Grounding.ConvLines, line, Prompts.Sentences(said));
    }

    // At most two of the lines the pawn knows of (every spoken line, and its own thoughts): its own first line and
    // the line addressed to it (the one before, else the one after), else the first two.
    private static List<ConversationLine> QuotedLines(EventPayload.Conversation payload, int? pawn)
    {
        var speakers = payload.Speakers ?? [];
        bool Own(ConversationLine line) => line.Speaker < speakers.Count && speakers[line.Speaker].Id == pawn;
        var lines = (payload.Lines ?? []).Where(line => line.Thought != true || Own(line)).ToList();
        var spoken = lines.FindIndex(Own);
        if (spoken < 0) return [.. lines.Take(2)];
        var other = spoken > 0 ? spoken - 1 : spoken + 1;
        return [.. new[] { spoken, other }.Distinct().Where(i => i < lines.Count).Order().Select(i => lines[i])];
    }

    // One line of facts for a payload. pawn is whose view the line is read from; names renders the placeholders of a
    // conversation's lines, the one payload that carries model text.
    public static string DescribePayload(EventPayload payload, int? pawn = null, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return payload switch
        {
            EventPayload.Note note => note.Text,
            EventPayload.ArtDescribed art => Prompts.Text(Prompts.Grounding.ArtDescribed, art.Title),
            EventPayload.Letter letter => !string.IsNullOrEmpty(letter.Text) && !string.Equals(letter.Text, letter.Label, StringComparison.Ordinal)
                ? Prompts.Text(Prompts.Grounding.Labelled, letter.Label, letter.Text)
                : letter.Label,
            EventPayload.Message message => message.Text,
            EventPayload.Death death => Death(death),
            EventPayload.Downed downed => Downed(downed),
            EventPayload.CarriedOff carried => string.IsNullOrEmpty(carried.Faction)
                ? Prompts.Text(Prompts.Grounding.CarriedOff, carried.Pawn.Name, carried.PawnKind, carried.Carrier.Name)
                : Prompts.Text(Prompts.Grounding.CarriedOffOf, carried.Pawn.Name, carried.PawnKind, carried.Carrier.Name, carried.Faction),
            EventPayload.MentalState mental => Mental(mental),
            EventPayload.Incident incident => Incident(incident),
            EventPayload.Tale tale => Tale(tale),
            EventPayload.Interaction interaction => Interaction(interaction),
            EventPayload.Thought thought => thought.Other is { } other
                ? Prompts.Text(Prompts.Grounding.ThoughtAbout, thought.Pawn.Name, thought.Label, Mood(thought.Mood), other.Name)
                : Prompts.Text(Prompts.Grounding.Thought, thought.Pawn.Name, thought.Label, Mood(thought.Mood)),
            EventPayload.Conversation conversation => DescribeConversation(conversation, pawn, names),
            _ => payload.ToJson(),
        };
    }

    // The stored event's payload described; a payload this build cannot read stays as its JSON.
    public static string DescribePayload(StoredEvent stored, int? pawn = null, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (stored.Fmt != EventPayload.Format) return stored.PayloadJson;
        try
        {
            return stored.DecodePayload() is { } payload ? DescribePayload(payload, pawn, names) : stored.PayloadJson;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return stored.PayloadJson;
        }
    }

    private static string Death(EventPayload.Death death) => (death.Cause, death.Killer) switch
    {
        ({ Length: > 0 } cause, { } killer) => Prompts.Text(Prompts.Grounding.DeathOfBy, death.Pawn.Name, death.PawnKind, cause, killer.Name),
        ({ Length: > 0 } cause, null) => Prompts.Text(Prompts.Grounding.DeathOf, death.Pawn.Name, death.PawnKind, cause),
        (_, { } killer) => Prompts.Text(Prompts.Grounding.DeathBy, death.Pawn.Name, death.PawnKind, killer.Name),
        _ => Prompts.Text(Prompts.Grounding.Death, death.Pawn.Name, death.PawnKind),
    };

    private static string Downed(EventPayload.Downed downed) => (downed.Cause, downed.Attacker) switch
    {
        ({ Length: > 0 } cause, { } attacker) => Prompts.Text(Prompts.Grounding.DownedOfBy, downed.Pawn.Name, downed.PawnKind, cause, attacker.Name),
        ({ Length: > 0 } cause, null) => Prompts.Text(Prompts.Grounding.DownedOf, downed.Pawn.Name, downed.PawnKind, cause),
        (_, { } attacker) => Prompts.Text(Prompts.Grounding.DownedBy, downed.Pawn.Name, downed.PawnKind, attacker.Name),
        _ => Prompts.Text(Prompts.Grounding.Downed, downed.Pawn.Name, downed.PawnKind),
    };

    private static string Mental(EventPayload.MentalState mental) => (mental.Other, mental.Reason) switch
    {
        ({ } other, { Length: > 0 } reason) => Prompts.Text(Prompts.Grounding.MentalAgainstReason, mental.Pawn.Name, mental.Label, other.Name, reason),
        ({ } other, _) => Prompts.Text(Prompts.Grounding.MentalAgainst, mental.Pawn.Name, mental.Label, other.Name),
        (null, { Length: > 0 } reason) => Prompts.Text(Prompts.Grounding.MentalReason, mental.Pawn.Name, mental.Label, reason),
        _ => Prompts.Text(Prompts.Grounding.Mental, mental.Pawn.Name, mental.Label),
    };

    private static string Incident(EventPayload.Incident incident)
    {
        var faction = !string.IsNullOrEmpty(incident.Faction);
        var line = (faction, incident.Points >= 0) switch
        {
            (true, true) => Prompts.Text(Prompts.Grounding.IncidentByPoints, incident.Label, incident.Faction!, incident.Points),
            (true, false) => Prompts.Text(Prompts.Grounding.IncidentBy, incident.Label, incident.Faction!),
            (false, true) => Prompts.Text(Prompts.Grounding.IncidentPoints, incident.Label, incident.Points),
            _ => incident.Label,
        };
        return string.IsNullOrEmpty(incident.LetterText) ? line : Prompts.Text(Prompts.Grounding.Labelled, line, incident.LetterText);
    }

    // A tale's pawn symbols (TaleDef.firstPawnSymbol and secondPawnSymbol, the game's grammar keys) the prompt names as
    // roles; another symbol leaves the name bare.
    private static string Tale(EventPayload.Tale tale)
    {
        var pawns = tale.Pawns ?? [];
        var symbols = tale.Symbols ?? [];
        var named = pawns.Select((person, i) =>
            i < symbols.Count && TaleRoles.TryGetValue(symbols[i].ToUpperInvariant(), out var role) ? Prompts.Text(role, person.Name) : person.Name);
        return pawns.Count == 0 ? tale.Label : Prompts.Text(Prompts.Grounding.Labelled, tale.Label, Prompts.ListComma(named));
    }

    private static string Interaction(EventPayload.Interaction interaction)
    {
        var line = interaction.Recipient is { } recipient
            ? Prompts.Text(Prompts.Grounding.InteractionWith, interaction.Initiator.Name, interaction.Label, recipient.Name)
            : Prompts.Text(Prompts.Grounding.Interaction, interaction.Initiator.Name, interaction.Label);
        var outcomes = (interaction.Outcome ?? []).Where(Outcomes.ContainsKey).Select(outcome => Prompts.Text(Outcomes[outcome])).ToList();
        return outcomes.Count == 0 ? line : Prompts.Text(Prompts.Grounding.InteractionOutcome, line, Prompts.ListComma(outcomes));
    }

    private static string Mood(int mood) => (mood >= 0 ? "+" : "") + mood.ToString(CultureInfo.InvariantCulture);

    private static string EventLine(StoredEvent stored, string what, string? notes)
    {
        var time = DescribeTick(stored.Tick);
        var kind = DescribeKind(stored.Kind);
        return "- " + (notes is null
            ? Prompts.Text(Prompts.Grounding.EventLine, time, kind, what)
            : Prompts.Text(Prompts.Grounding.EventLineNoted, time, kind, what, notes));
    }

    // An event as a line of a pawn's recent events: the time, the kind, the facts, and in brackets the pawn's role
    // in it and its score when one is known.
    public static string DescribeEvent(StoredEvent stored, int? pawn = null, SalienceRow? salience = null, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var role = pawn is { } p ? stored.Pawns.Where(e => e.Pawn == p).Select(e => (PawnRole?)e.Role).FirstOrDefault() : null;
        var roleNote = role is { } r && Enum.IsDefined(r) ? DescribeRole(r) : null;
        var salienceNote = salience is null ? null : Prompts.Text(Prompts.Grounding.EventSalience, salience.Score);
        var notes = roleNote is not null && salienceNote is not null
            ? Prompts.Text(Prompts.Grounding.EventNotes, roleNote, salienceNote)
            : roleNote ?? salienceNote;
        return EventLine(stored, DescribePayload(stored, pawn, names), notes);
    }

    // A top memory as a prompt line: the event, its score, its decay class and the reason, names rendered.
    public static string DescribeMemory(PawnMemory memory, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        var salience = memory.Salience;
        var decay = DescribeDecay(salience.Decay);
        var notes = string.IsNullOrEmpty(salience.Reason)
            ? Prompts.Text(Prompts.Grounding.MemoryNote, salience.Score, decay)
            : Prompts.Text(Prompts.Grounding.MemoryNoteReason, salience.Score, decay, Render(salience.Reason, names));
        return EventLine(memory.Event, DescribePayload(memory.Event, salience.Pawn, names), notes);
    }

    private static readonly string[] PersonaSlots = ["temperament", "speech", "outlook", "wants", "fears", "habit"];

    // A persona's six slots as one line (wants and fears each a listed run of phrases); an empty slot reads "-".
    // The secret is never one of them: only a conversation's topics carry it.
    public static string DescribePersona(IReadOnlyDictionary<string, string> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var values = PersonaSlots.Select(slot => (object)(slots.TryGetValue(slot, out var text) && text.Length > 0 ? text : "-")).ToArray();
        return Prompts.Text(Prompts.Grounding.PersonaLine, values);
    }

    // The other pawns the events name, each once in order of appearance, with the gender when the ledger has it ("Morg
    // (male), Icamdue (female)"), so a text about them refers to them rightly; "-" when there are none.
    public static string DescribePeople(IEnumerable<StoredEvent> events, int pawn)
    {
        ArgumentNullException.ThrowIfNull(events);
        var people = new Dictionary<int, PawnRef>();
        var order = new List<int>();
        foreach (var reference in events.SelectMany(PayloadPeople.Of))
        {
            if (reference.Id == pawn) continue;
            if (!people.TryGetValue(reference.Id, out var known)) order.Add(reference.Id);
            if (known is null || string.IsNullOrEmpty(known.Gender)) people[reference.Id] = reference;
        }
        var listed = Prompts.ListComma(order.Select(id => people[id]).Select(p => string.IsNullOrEmpty(p.Gender) ? p.Name : $"{p.Name} ({p.Gender})"));
        return listed.Length > 0 ? listed : "-";
    }

    // A pawn's stored part as a prompt line, its placeholders rendered: the memory, the origin paragraph, the persona,
    // the saga and the player's notes. Other kinds (the encounter, the Bio tab switch) are bookkeeping or history the
    // origin already tells, and give null, as does a part with no text. Only the fields a prompt shows are read, so the
    // language, openness and secret a row keeps beside them never reach it.
    public static string? DescribeState(string kind, string payloadJson, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(payloadJson);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payloadJson);
        }
        catch (JsonException)
        {
            return null;
        }
        using (document)
        {
            var payload = document.RootElement;
            string Text(JsonElement element, string field) => Render(Field(element, field), names);
            switch (kind)
            {
                case PawnMemoryState.Kind:
                    return Text(payload, "text") is { Length: > 0 } memory ? Prompts.Text(Prompts.Grounding.StateMemory, memory) : null;
                case PawnOrigin.Kind:
                    var origin = Text(payload, "text");
                    if (origin.Length == 0) origin = Prompts.Sentences([Text(payload, "childhood"), Text(payload, "adulthood")]);
                    return origin.Length > 0 ? Prompts.Text(Prompts.Grounding.StateOrigin, origin) : null;
                case Persona.Kind:
                    var slots = PersonaSlots.ToDictionary(slot => slot, slot => Phrases(payload, slot, names), StringComparer.Ordinal);
                    return slots.Values.Any(text => text.Length > 0) ? Prompts.Text(Prompts.Grounding.StatePersona, DescribePersona(slots)) : null;
                case PawnSaga.Kind:
                    var told = Entries(payload, names);
                    return told.Count > 0 ? Prompts.Text(Prompts.Grounding.StateSaga, Prompts.Sentences(told)) : null;
                case ProfileRow.Kind:
                    return Text(payload, "text") is { Length: > 0 } notes ? Prompts.Text(Prompts.Grounding.StateNotes, notes) : null;
                default:
                    return null;
            }
        }
    }

    private static List<string> Entries(JsonElement payload, IReadOnlyDictionary<string, string>? names)
    {
        var told = new List<string>();
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return told;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("tick", out var tick) || tick.ValueKind != JsonValueKind.Number || !tick.TryGetInt64(out var at))
                continue;
            var text = Render(Field(entry, "text"), names);
            if (text.Length > 0) told.Add(Prompts.Text(Prompts.Grounding.Labelled, DescribeTick(at), text));
        }
        return told;
    }

    // A stored persona slot as text: a phrase list (each {"text": ...}), one phrase object, or the one string a row
    // from before phrase lists holds.
    private static string Phrases(JsonElement payload, string slot, IReadOnlyDictionary<string, string>? names)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(slot, out var found)) return "";
        return found.ValueKind switch
        {
            JsonValueKind.Array => Prompts.ListAnd(found.EnumerateArray().Select(item => Render(Field(item, "text"), names))),
            JsonValueKind.Object => Render(Field(found, "text"), names),
            _ => Render(Field(payload, slot), names),
        };
    }

    // A string field with its whitespace folded; "" for anything else.
    private static string Field(JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            ? string.Join(' ', value.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            : "";

    private static string Render(string text, IReadOnlyDictionary<string, string>? names) =>
        names is null ? NameTokens.RenderStored(text) : NameTokens.Render(text, key => names.TryGetValue(key, out var name) ? name : null);

    // The pawn's current state, top memories and recent events as prompt text, within a character budget.
    //
    // rebuiltThrough is for a consolidation that re-sorts the pawn's history from the start: only what that run has
    // written so far anchors it, so the memory row counts only when it is the one written through exactly that seq
    // (never for the first window, at 0), and the top memories only score events at or before it.
    //
    // Lines are added in order of value: the state first, then the top memories with their decay class and reason,
    // heaviest first, then events from the newest back, so trimming drops the oldest events before anything else. A
    // line that would exceed the budget ends the block. nowTick defaults to the newest visible event's tick when the
    // caller does not pass the game's clock. A limit of 0 leaves the recent events out.
    public static string Block(LedgerQuery query, int pawn, long sinceTick = 0, int budgetChars = 4000, int limit = 50, long? nowTick = null,
        DecayPolicy? policy = null, int memoryLimit = 10, long? rebuiltThrough = null, IReadOnlyDictionary<string, string>? names = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        var lines = new List<string> { Prompts.Text(Prompts.Grounding.AnchorsState) };
        foreach (var row in query.LatestStatesForKey(PawnMemoryState.Key(pawn)))
        {
            if (rebuiltThrough is { } through && string.Equals(row.Kind, PawnMemoryState.Kind, StringComparison.Ordinal)
                && (through <= 0 || PawnMemoryState.FromJson(row.PayloadJson)?.ConsolidatedThroughSeq != through))
                continue;
            if (DescribeState(row.Kind, row.PayloadJson, names) is { } described) lines.Add("- " + described);
        }
        if (lines.Count == 1) lines.Add("- " + Prompts.Text(Prompts.Grounding.AnchorsNone));

        var recent = limit > 0 ? query.EventsForPawn(pawn, sinceTick, limit) : [];
        var now = nowTick ?? (query.RecentEvents(1) is [var newest, ..] ? newest.Tick : 0);
        var memories = query.TopMemories(pawn, memoryLimit, now, policy, rebuiltThrough);
        lines.Add(Prompts.Text(Prompts.Grounding.AnchorsMemories));
        lines.AddRange(memories.Select(memory => DescribeMemory(memory, names)));
        if (memories.Count == 0) lines.Add("- " + Prompts.Text(Prompts.Grounding.AnchorsNone));

        if (limit > 0)
        {
            lines.Add(Prompts.Text(Prompts.Grounding.AnchorsRecent));
            var scored = recent.Count == 0
                ? []
                : query.SalienceForPawn(pawn, recent.Min(e => e.Seq) - 1).ToDictionary(row => row.EventSeq);
            lines.AddRange(recent.Select(stored => DescribeEvent(stored, pawn, scored.GetValueOrDefault(stored.Seq), names)));
            if (recent.Count == 0) lines.Add("- " + Prompts.Text(Prompts.Grounding.AnchorsNone));
        }
        return WithinBudget(lines, budgetChars);
    }

    private static string WithinBudget(List<string> lines, int budgetChars)
    {
        var block = new List<string>();
        var used = 0;
        foreach (var line in lines)
        {
            var cost = line.Length + (block.Count > 0 ? 1 : 0);
            if (used + cost > budgetChars) break;
            block.Add(line);
            used += cost;
        }
        return string.Join('\n', block);
    }
}
