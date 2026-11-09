namespace AICore;

// One prompt string: the keyed name the mod's Languages folder translates it under, and the English text, a
// composite format whose {n} placeholders are numbered in the English argument order. Prompts.Text fills one.
public readonly record struct PromptKey(string Key, string English);

// Every word a prompt puts around the facts it shows, grouped by the job that uses it. The English text is the
// fallback and the measure a translation is checked against (TextFrame.Checked).
public static partial class Prompts
{
    public static class Artworks
    {
        public static readonly PromptKey ArtShort = new("RWAI_PromptArtShort", "Type: {0}\nMaterial: {1}\nQuality: {2}");
        public static readonly PromptKey Art = new("RWAI_PromptArt", "The artwork, as the game describes it:\n{0}\nTitle: {1}\n{2}");
        public static readonly PromptKey ArtTale = new("RWAI_PromptArtTale", "The event it depicts, from the colony's records:\nEvent: {0}\nDate: {1}\nPlace: {2}\nPeople: {3}");
        public static readonly PromptKey ArtTaskTale = new("RWAI_PromptArtTaskTale", "Give the artwork a new title of a few words, and write its lore: the story behind what it shows, in three to six sentences. The game's description paints the scene, and its details are the game's own invention; the record of the event is what happened. Keep the people, the event and the date exactly as the record gives them: everyone in it lives through the event unless the record tells of a death, and the date keeps the month name of the colony's own calendar as the record spells it. Invent only what the record leaves open, such as motives, mood and what the colony made of it. Let the tone follow the piece, from grave to wry. Write the title and the lore in the language of these instructions.");
        public static readonly PromptKey ArtTask = new("RWAI_PromptArtTask", "Give the artwork a new title of a few words, and write its lore: the story behind what it shows, in three to six sentences. The scene is the game's own invention; build on what it shows, and invent the people's motives, the mood and what the colony made of it. Let the tone follow the piece, from grave to wry. Write the title and the lore in the language of these instructions.");
        public static readonly PromptKey ArtAuthor = new("RWAI_PromptArtAuthor", "The artist who made it: {0}\n{1}");
        public static readonly PromptKey ArtTaskArtist = new("RWAI_PromptArtTaskArtist", "Let the lore show something of the artist's hand, true to what is known of them.");
        public static readonly PromptKey ArtTaskNamedTale = new("RWAI_PromptArtTaskNamedTale", "The artwork keeps its name: give the title exactly as the game gives it, and write its lore: the story behind what it shows, in three to six sentences, calling the piece by that name wherever the lore names it. The game's description paints the scene, and its details are the game's own invention; the record of the event is what happened. Keep the people, the event and the date exactly as the record gives them: everyone in it lives through the event unless the record tells of a death, and the date keeps the month name of the colony's own calendar as the record spells it. Invent only what the record leaves open, such as motives, mood and what the colony made of it. Let the tone follow the piece, from grave to wry. Write the lore in the language of these instructions.");
        public static readonly PromptKey ArtTaskNamed = new("RWAI_PromptArtTaskNamed", "The artwork keeps its name: give the title exactly as the game gives it, and write its lore: the story behind what it shows, in three to six sentences, calling the piece by that name wherever the lore names it. The scene is the game's own invention; build on what it shows, and invent the people's motives, the mood and what the colony made of it. Let the tone follow the piece, from grave to wry. Write the lore in the language of these instructions.");
        public static readonly PromptKey ArtDeceased = new("RWAI_PromptArtDeceased", "The one who lies in it: {0}\nDied: {1}\n{2}");
        public static readonly PromptKey ArtTaskDeceased = new("RWAI_PromptArtTaskDeceased", "The piece is the plate of a sarcophagus: let its lore honour the one who lies in it, true to what is known of them.");
    }

    public static class Books
    {
        public static readonly PromptKey Book = new("RWAI_PromptBook", "The book, as the game describes it:\nType: {0}\nQuality: {1}\nTitle: {2}\n{3}");
        public static readonly PromptKey BookEffects = new("RWAI_PromptBookEffects", "What reading it does:\nTeaches the skills: {0}\nAdvances the research: {1}\nAdvances the study of dark entities: {2}\nReading pleasure: {3}\nChance of a mental break per hour of reading: {4}");
        public static readonly PromptKey BookQuest = new("RWAI_PromptBookQuest", "It holds a lead to something worth seeking out.");
        public static readonly PromptKey BookTask = new("RWAI_PromptBookTask", "Give the book a new title of a few words, and write the blurb on its cover: two to four sentences on what lies inside and why one would read it. The game's description is the game's own invention; build on it freely. Keep what reading the book teaches and does exactly as given, and let the book's subject follow from it. Let the tone follow the kind of book, from dry to lurid. Write the title and the blurb in the language of these instructions.");
    }

    public static class Epitaphs
    {
        public static readonly PromptKey Epitaph = new("RWAI_PromptEpitaph", "Who lies here:\nName: {0}\nGender: {1}\nAge: {2}\nDied: {3}\nResting place: {4}\n{5}");
        public static readonly PromptKey EpitaphDeath = new("RWAI_PromptEpitaphDeath", "How they died: {0}");
        public static readonly PromptKey EpitaphTask = new("RWAI_PromptEpitaphTask", "Write the epitaph carved on their resting place: one line of at most 120 characters that honours them, true to what is known of them. Write the epitaph in the language of these instructions.");
    }

    public static class Relics
    {
        public static readonly PromptKey Relic = new("RWAI_PromptRelic", "The relic:\nName: {0}\nKind: {1}\nMaterial: {2}");
        public static readonly PromptKey RelicIdeo = new("RWAI_PromptRelicIdeo", "The ideoligion that holds it sacred:\nName: {0}\nCulture: {1}\nMemes: {2}\nDeities: {3}");
        public static readonly PromptKey RelicScripture = new("RWAI_PromptRelicScripture", "The ideoligion's own words about itself:\n{0}");
        public static readonly PromptKey RelicTask = new("RWAI_PromptRelicTask", "Write the legend of this relic as the faithful of the ideoligion tell it: three to five sentences on where it came from and why it is holy. Write the legend in the language of these instructions.");
        public static readonly PromptKey RelicTaskCanon = new("RWAI_PromptRelicTaskCanon", "The ideoligion's own words are canon: keep every fact they state and set the legend within them.");
        public static readonly PromptKey RelicTaskDeities = new("RWAI_PromptRelicTaskDeities", "Name the deities only as the record above gives them.");
    }

    public static class Consolidation
    {
        public static readonly PromptKey Consolidate = new("RWAI_PromptConsolidate", "You are the memory of {0}, a colonist in a RimWorld colony. Age: {1}. Gender: {2}. Traits: {3}. Mood right now: {4} out of 100.\n\nEarlier memories of {0}:\n{5}\n\nWhile awake, {0} took part in or noticed these {6} events, oldest first. Each line gives the event number in brackets, the time, the kind of event, what happened, and how {0} was there (as doer, subject, victim, witness, or heard it).\n{7}\nThe others in these events: {8}.\n\n{0} is resting now, and the mind sorts the day. Go through the events in the order given. For each one write:\n- reason: one short clause, from {0}'s point of view, saying why the event matters to {0} or why it passes by;\n- score: a whole number from 0 to 10 for how much the event matters to {0}, judged against the earlier memories, where 0 is forgotten by morning and 10 changes {0}'s life;\n- decay: how long the event stays with {0}: fleeting for about a day, ordinary for about two weeks, lasting for a season, permanent for good;\n- open: whether {0} would bring it up: open (would tell anyone), close (only to someone close), private (keeps it to themselves).\nThen write memory: two to four sentences written fresh in your own words, opening with the name {0} and speaking of {0} in the third person throughout, that fold today's events into the earlier memories, keeping what still matters and letting go of what faded.\nWrite the reasons and the memory in the language of these instructions, and keep names exactly as written.");
    }

    public static class Storytelling
    {
        public static readonly PromptKey Storyteller = new("RWAI_PromptStoryteller", "You are the storyteller of a RimWorld colony. You tell of its people the way a game master tells of a character at the table: in the third person, vivid and concrete, a little elevated, and true to the record of them.");
        public static readonly PromptKey Origin = new("RWAI_PromptOrigin", "The record of {0} before joining the colony. Age: {1}. Gender: {2}. Traits: {3}.\n{4}\n\nWrite text: the origin of {0}, one paragraph of five or six sentences, about 600 characters, opening with the name {0}, the way a game master opens the tale of a character at the table. {5}\nThe record gives the bones; tell the life fresh, in your own words and images, one moment to a sentence. Let the traits and skills show through what {0} did, chose or said, and turn each backstory event into a scene of your own, with its own place, people and detail. Name people, places and incidents wherever the record leaves room for them, and keep true every fact it gives: what happened in each backstory, the traits, the relations and the ages.\nWrite in the language of these instructions, and keep names exactly as written.");
        public static readonly PromptKey OriginAdult = new("RWAI_PromptOriginAdult", "Weave the childhood and the adulthood into one life: how the child became the adult, what happened between the two, and what brought {0} to the colony.");
        public static readonly PromptKey OriginChild = new("RWAI_PromptOriginChild", "Tell the childhood of {0} as one life so far: where {0} came from, how {0} grew up, and what brought {0} to the colony.");
        public static readonly PromptKey OriginBirth = new("RWAI_PromptOriginBirth", "Tell the birth of {0} in the colony and the years that followed there, up to the person {0} is today.");
        public static readonly PromptKey OriginEncounter = new("RWAI_PromptOriginEncounter", "Where and how {0} was first met: {1}");
        public static readonly PromptKey OriginAdultMet = new("RWAI_PromptOriginAdultMet", "Weave the childhood and the adulthood into one life: how the child became the adult, what happened between the two, and what led {0} to the place where {0} was first met.");
        public static readonly PromptKey OriginChildMet = new("RWAI_PromptOriginChildMet", "Tell the childhood of {0} as one life so far: where {0} came from, how {0} grew up, and what led {0} to the place where {0} was first met.");
        public static readonly PromptKey OriginClose = new("RWAI_PromptOriginClose", "Close the paragraph with where {0} is now and how {0} came to be there, as the record of that first meeting tells it; when the paragraph is short of room, keep this to one clause.");
        public static readonly PromptKey OriginMadeEncounter = new("RWAI_PromptOriginMadeEncounter", "Where and how {0} was made: {1}");
        public static readonly PromptKey OriginMade = new("RWAI_PromptOriginMade", "{0} was never met: the colony made {0}, built, printed or grown there. Tell the backstories as what {0} was made to be and the memories {0} was made with, and close the paragraph with the making of {0} in the colony and the first days there, as the record of it tells; when the paragraph is short of room, keep this to one clause.");
        public static readonly PromptKey Split = new("RWAI_PromptSplit", "The origin of {0}, canon. Age: {1}. Gender: {2}. Traits: {3}.\n{4}\n\nRetell this origin as the backstory texts of {0}, in the manner of the game's own backstory descriptions: compact, in the third person, two or three sentences each, drawn only from what the origin tells of that period.\n{5}\nWrite in the language of these instructions, and keep names exactly as written.");
        public static readonly PromptKey SplitChildhood = new("RWAI_PromptSplitChildhood", "- childhood: the years of {0} as a child, opening with the name {0}.");
        public static readonly PromptKey SplitChild = new("RWAI_PromptSplitChild", "- childhood: the whole life of {0} before the colony, opening with the name {0}.");
        public static readonly PromptKey SplitOpen = new("RWAI_PromptSplitOpen", "- open: one word for each numbered sentence of the origin below, {0} in all, in order: whether {1} would bring it up: open (would tell anyone), close (only to someone close), private (keeps it to themselves).\n{2}");
        public static readonly PromptKey SplitAdulthood = new("RWAI_PromptSplitAdulthood", "- adulthood: the grown life of {0} before the colony, naming {0}.");
        public static readonly PromptKey PersonaSystem = new("RWAI_PromptPersonaSystem", "You're a RimWorld DM. You invent personalities. They don't reference the backstory.\n\nOne lowercase adjective each:\nTemperament: how they feel and react.\nSpeech: how they talk.\nOutlook: how they see the days ahead.\n\nTwo or three lowercase phrases:\nWants: what they want most, from the deep to the everyday.\nFears: what they dread most, from the deep to the petty.\n\nOne short lowercase phrase:\nHabit: a small quirk of theirs off duty.\nSecret: the reason behind something they did, kept from all but a partner or close kin.\n\nEach phrase stays under 60 characters. Label each want, fear, and habit as open to anyone, only told to someone close, or kept private.");
        public static readonly PromptKey PersonaWho = new("RWAI_PromptPersonaWho", "{0}, {1}");
        public static readonly PromptKey PersonaWhoAge = new("RWAI_PromptPersonaWhoAge", "{0}");
        public static readonly PromptKey Persona = new("RWAI_PromptPersona", "{0} ({1}): {2}.\n{3}");
        public static readonly PromptKey PersonaUntraited = new("RWAI_PromptPersonaUntraited", "{0} ({1}).\n{2}");
        public static readonly PromptKey Saga = new("RWAI_PromptSaga", "The saga of {0}, a colonist. Age: {1}. Gender: {2}. Traits: {3}.\n\nThe origin of {0}:\n{4}\n\nThe persona of {0}: {5}\n\nThe saga so far, oldest first, each entry with its number in brackets:\n{6}\n\nThe moment that will be told of {0} for years:\n{7}\nAround it, as {0} lived it:\n{8}\nThe others in these events: {9}.\n\nWrite text: the next entry of the saga, one or two sentences opening with the name {0}, telling this moment the way a game master recounts a deed at the table. Keep to the events as written, including who did what to whom; the persona colours how {0} met the moment.\n{10}\nWrite in the language of these instructions, and keep names exactly as written.");
        public static readonly PromptKey SagaRoom = new("RWAI_PromptSagaRoom", "Then write retire: null, since the saga has room for the new entry.");
        public static readonly PromptKey SagaFull = new("RWAI_PromptSagaFull", "The saga holds {0} entries, its limit, so one entry gives way. Then write retire: the number in brackets of the entry that matters least to the story of {1}, or -1 to keep the saga as it is and let the new moment go.");
        public static readonly PromptKey MomentReason = new("RWAI_PromptMomentReason", "{0}; {1}");
    }

    public static class Talk
    {
        public static readonly PromptKey ConverseSystem = new("RWAI_PromptConverseSystem", "You're a RimWorld DM. You roleplay.");
        public static readonly PromptKey ConverseFieldTopics = new("RWAI_PromptConverseFieldTopics", "Topics: the ids of the listed items included in the interaction. Less is more.");
        public static readonly PromptKey ConverseFieldInteraction = new("RWAI_PromptConverseFieldInteraction", "The interaction: {0} opens it; each line is either spoken aloud (use double quotes) or a thought that person keeps to themselves, in their own words (use asterisks), and the same person may go twice in a row. Write with that person's own voice and thoughts, true to how they feel. Play the moment out, so the outcome appears natural. {1} characters max between them.");
        public static readonly PromptKey ConverseFieldInteractionGroup = new("RWAI_PromptConverseFieldInteractionGroup", "The interaction: {0} opens it, then anyone of them speaks, in any order; each line is either spoken aloud (use double quotes) or a thought that person keeps to themselves, in their own words (use asterisks). Write with each person's own voice and thoughts, true to how they feel, and let everyone gathered have a say. Play the moment out. {1} characters max between them.");
        public static readonly PromptKey ConverseFieldInteractionAlone = new("RWAI_PromptConverseFieldInteractionAlone", "The interaction: what this one person says or thinks, alone; each line is either spoken aloud (use double quotes) or a thought kept to themselves, in their own words (use asterisks). Write with that person's own voice and thoughts, true to how they feel. {0} characters max in all.");
        public static readonly PromptKey ConverseFieldInteractionRemark = new("RWAI_PromptConverseFieldInteractionRemark", "The interaction: how {0} reacts on the spot to what just happened, as it strikes them; each line is either blurted aloud (use double quotes) or a thought kept to themselves, in their own words (use asterisks). A reaction, not a report: no retelling of what everyone could see. True to how they feel about it and about those it happened to. {1} characters max in all.");
        public static readonly PromptKey ConverseFieldInteractionRemarkPair = new("RWAI_PromptConverseFieldInteractionRemarkPair", "The interaction: {0} reacts first, on the spot, to what just happened, and the other answers: a few quick words between them as it strikes them; each line is either said aloud (use double quotes) or a thought that person keeps to themselves, in their own words (use asterisks). A reaction, not a report: no retelling of what both could see. True to how each feels about it and about those it happened to. {1} characters max between them.");
        public static readonly PromptKey ConverseFieldChanges = new("RWAI_PromptConverseFieldChanges", "Changes: how the exchange left each of them. Choose reaction from the words offered for that pair and opinion as a whole number within that thought's range; the further from zero, the stronger the effect.");
        public static readonly PromptKey ConverseFieldEscalation = new("RWAI_PromptConverseFieldEscalation", "Escalation: how things stand between them afterwards, as one of the words listed under that heading.");
        public static readonly PromptKey ConverseFieldKnows = new("RWAI_PromptConverseFieldKnows", "Knows: for each pair A→B, what A now holds of B. learned: one fact of B's life, past, plans or wishes that B told or showed in this exchange and that will still hold in ten days, as a short sentence of at most {0} characters, or an empty list. impression: how A sees B after this exchange, in A's own words, one line of at most {1} characters.");
        public static readonly PromptKey ConverseFieldGist = new("RWAI_PromptConverseFieldGist", "Gist: a summary of the encounter, in a short phrase of at most {0} characters.");
        public static readonly PromptKey ConverseAboutSide = new("RWAI_PromptConverseAboutSide", "{0} is {1}.");
        public static readonly PromptKey ConverseAboutDid = new("RWAI_PromptConverseAboutDid", "Just before, {0} {1}.");
        public static readonly PromptKey ConverseCard = new("RWAI_PromptConverseCard", "{0} ({1}, {2}): {3}");
        public static readonly PromptKey ConverseCardBare = new("RWAI_PromptConverseCardBare", "{0} ({1}, {2}).");
        public static readonly PromptKey ConverseAbout = new("RWAI_PromptConverseAbout", "About {0}, who is spoken of and takes no part:\n{1}");
        public static readonly PromptKey ConverseAboutGender = new("RWAI_PromptConverseAboutGender", "About {0} ({1}), who is spoken of and takes no part:\n{2}");
        public static readonly PromptKey ConverseScene = new("RWAI_PromptConverseScene", "Where and when it happens: {0}");
        public static readonly PromptKey ConverseShared = new("RWAI_PromptConverseShared", "Lately between them: {0}");
        public static readonly PromptKey ConverseSituation = new("RWAI_PromptConverseSituation", "How {0} is right now: {1}");
        public static readonly PromptKey ConverseImpression = new("RWAI_PromptConverseImpression", "How {0} sees {1}: {2}");
        public static readonly PromptKey ConverseSeed = new("RWAI_PromptConverseSeed", "What happens: {0}");
        public static readonly PromptKey ConverseSaw = new("RWAI_PromptConverseSaw", "{0} saw it happen.");
        public static readonly PromptKey ConverseHeard = new("RWAI_PromptConverseHeard", "{0} did not see it, only heard it from nearby.");
        public static readonly PromptKey ConverseFelt = new("RWAI_PromptConverseFelt", "{0} did not see it; {0} has just taken it in, and feels it.");
        public static readonly PromptKey ConverseHearing = new("RWAI_PromptConverseHearing", "Within earshot: {0}.");
        public static readonly PromptKey ConverseTopicsHead = new("RWAI_PromptConverseTopicsHead", "{0} might bring up:");
        public static readonly PromptKey ConverseTalkedHead = new("RWAI_PromptConverseTalkedHead", "Past interactions:");
        public static readonly PromptKey ConverseTalkedItem = new("RWAI_PromptConverseTalkedItem", "- [{0}] {1}.");
        public static readonly PromptKey ConverseTopic = new("RWAI_PromptConverseTopic", "- [{0}] {1}: {2}");
        public static readonly PromptKey ConverseTopicBare = new("RWAI_PromptConverseTopicBare", "- [{0}] {1}");
        public static readonly PromptKey ConverseEndingBlows = new("RWAI_PromptConverseEndingBlows", "How it ends: they come to blows, and the last line is where the fight breaks out.");
        public static readonly PromptKey ConverseEndingRomanceAccepted = new("RWAI_PromptConverseEndingRomanceAccepted", "How it ends: {0} returns {1}'s feelings, and the two become lovers. Let the lines lead there, so the yes is plain from the words.");
        public static readonly PromptKey ConverseEndingRomanceRebuffed = new("RWAI_PromptConverseEndingRomanceRebuffed", "How it ends: {0} turns {1} down. Let the lines lead there, so the refusal is plain from the words.");
        public static readonly PromptKey ConverseEndingProposalAccepted = new("RWAI_PromptConverseEndingProposalAccepted", "How it ends: {0} asks {1} to marry, and {1} says yes.");
        public static readonly PromptKey ConverseEndingProposalRejected = new("RWAI_PromptConverseEndingProposalRejected", "How it ends: {0} asks {1} to marry, and {1} says no.");
        public static readonly PromptKey ConverseEndingBrokeUp = new("RWAI_PromptConverseEndingBrokeUp", "How it ends: {0} ends the relationship with {1}, here and now, and the last line leaves no doubt of it.");
        public static readonly PromptKey ConverseEndingTalkedOut = new("RWAI_PromptConverseEndingTalkedOut", "How it ends: {0} comes close to ending the relationship with {1}, and the two talk it through and stay together, for now.");
        public static readonly PromptKey ConverseEndingRecruited = new("RWAI_PromptConverseEndingRecruited", "How it ends: {0} agrees to join the colony.");
        public static readonly PromptKey ConverseEndingResistanceBroken = new("RWAI_PromptConverseEndingResistanceBroken", "How it ends: {0} has no resistance left to joining, though {0} has not said yes yet.");
        public static readonly PromptKey ConverseEndingResistanceWorn = new("RWAI_PromptConverseEndingResistanceWorn", "How it ends: {0} still refuses to join, a little less firmly than before.");
        public static readonly PromptKey ConverseNone = new("RWAI_PromptConverseNone", "{0}: it passes, and nothing more comes of it");
        public static readonly PromptKey ConverseColdShoulder = new("RWAI_PromptConverseColdShoulder", "{0}: the offended one refuses to talk with the other for a while");
        public static readonly PromptKey ConverseEscalationsHead = new("RWAI_PromptConverseEscalationsHead", "How things may stand between them afterwards (escalation):");
        public static readonly PromptKey ConverseSocialFight = new("RWAI_PromptConverseSocialFight", "{0}: it comes to blows");
    }

    public static class Translations
    {
        public static readonly PromptKey Translate = new("RWAI_PromptTranslate", "Texts from the story of one person in a RimWorld colony, each after its key in brackets:\n{0}\n\nWrite each text again in the language of these instructions, under the same key. Keep everything it tells: every fact, detail and event, in the same order, the same person and the same voice, the way a storyteller at home in this language would tell it, with this language's own punctuation. Keep each text about as long as it is now, write a one-word text as one word, and add nothing.");
        public static readonly PromptKey TranslateNames = new("RWAI_PromptTranslateNames", "Each of {0} stands for a name. Copy every marker exactly as written, where the name belongs in the sentence, and write nothing in its place or beside it.");
        public static readonly PromptKey TranslateLost = new("RWAI_PromptTranslateLost", "[{0}] lost the marker {1}");
        public static readonly PromptKey TranslateExtra = new("RWAI_PromptTranslateExtra", "[{0}] has the marker {1}, which its text does not have");
        public static readonly PromptKey TranslateGlossed = new("RWAI_PromptTranslateGlossed", "[{0}] writes a name beside the marker {1}; write the marker alone");
    }

    public static class Replies
    {
        public static readonly PromptKey JsonOnly = new("RWAI_PromptJsonOnly", "Reply with one JSON object only, nothing before or after it, matching this JSON schema exactly:\n{0}");
        public static readonly PromptKey Retry = new("RWAI_PromptRetry", "Your previous reply did not fit the required shape: {0}\nReply once more in exactly the shape asked for, with that corrected.");
    }

    public static class Lists
    {
        public static readonly PromptKey ListAnd = new("RWAI_PromptListAnd", "{0} and {1}");
        public static readonly PromptKey ListComma = new("RWAI_PromptListComma", "{0}, {1}");
    }

    public static class Grounding
    {
        public static readonly PromptKey EventTime = new("RWAI_PromptEventTime", "day {0}, {1}h");
        public static readonly PromptKey KindNote = new("RWAI_PromptKindNote", "note");
        public static readonly PromptKey KindArt = new("RWAI_PromptKindArt", "art described");
        public static readonly PromptKey KindLetter = new("RWAI_PromptKindLetter", "letter");
        public static readonly PromptKey KindMessage = new("RWAI_PromptKindMessage", "message");
        public static readonly PromptKey KindDeath = new("RWAI_PromptKindDeath", "death");
        public static readonly PromptKey KindCarriedOff = new("RWAI_PromptKindCarriedOff", "carried off");
        public static readonly PromptKey CarriedOff = new("RWAI_PromptCarriedOff", "{0} ({1}) was carried off by {2}");
        public static readonly PromptKey CarriedOffOf = new("RWAI_PromptCarriedOffOf", "{0} ({1}) was carried off by {2} of {3}");
        public static readonly PromptKey KindDowned = new("RWAI_PromptKindDowned", "downed");
        public static readonly PromptKey KindMentalState = new("RWAI_PromptKindMentalState", "mental state");
        public static readonly PromptKey KindIncident = new("RWAI_PromptKindIncident", "incident");
        public static readonly PromptKey KindTale = new("RWAI_PromptKindTale", "tale");
        public static readonly PromptKey KindInteraction = new("RWAI_PromptKindInteraction", "interaction");
        public static readonly PromptKey KindThought = new("RWAI_PromptKindThought", "thought");
        public static readonly PromptKey KindConversation = new("RWAI_PromptKindConversation", "conversation");
        public static readonly PromptKey RoleSubject = new("RWAI_PromptRoleSubject", "as subject");
        public static readonly PromptKey RoleDoer = new("RWAI_PromptRoleDoer", "as doer");
        public static readonly PromptKey RoleVictim = new("RWAI_PromptRoleVictim", "as victim");
        public static readonly PromptKey RoleWitness = new("RWAI_PromptRoleWitness", "as witness");
        public static readonly PromptKey RoleHeard = new("RWAI_PromptRoleHeard", "heard it");
        public static readonly PromptKey EventSalience = new("RWAI_PromptEventSalience", "salience {0}");
        public static readonly PromptKey EventLine = new("RWAI_PromptEventLine", "{0}: {1}: {2}");
        public static readonly PromptKey EventLineNoted = new("RWAI_PromptEventLineNoted", "{0}: {1}: {2} ({3})");
        public static readonly PromptKey EventNotes = new("RWAI_PromptEventNotes", "{0}, {1}");
        public static readonly PromptKey MemoryNote = new("RWAI_PromptMemoryNote", "salience {0}, {1}");
        public static readonly PromptKey MemoryNoteReason = new("RWAI_PromptMemoryNoteReason", "salience {0}, {1}: {2}");
        public static readonly PromptKey DecayFleeting = new("RWAI_PromptDecayFleeting", "fleeting");
        public static readonly PromptKey DecayOrdinary = new("RWAI_PromptDecayOrdinary", "ordinary");
        public static readonly PromptKey DecayLasting = new("RWAI_PromptDecayLasting", "lasting");
        public static readonly PromptKey DecayPermanent = new("RWAI_PromptDecayPermanent", "permanent");
        public static readonly PromptKey ArtDescribed = new("RWAI_PromptArtDescribed", "described the art \"{0}\"");
        public static readonly PromptKey Labelled = new("RWAI_PromptLabelled", "{0}: {1}");
        public static readonly PromptKey Death = new("RWAI_PromptDeath", "{0} ({1}) died");
        public static readonly PromptKey DeathOf = new("RWAI_PromptDeathOf", "{0} ({1}) died of {2}");
        public static readonly PromptKey DeathBy = new("RWAI_PromptDeathBy", "{0} ({1}) died, killed by {2}");
        public static readonly PromptKey DeathOfBy = new("RWAI_PromptDeathOfBy", "{0} ({1}) died of {2}, killed by {3}");
        public static readonly PromptKey Downed = new("RWAI_PromptDowned", "{0} ({1}) was downed");
        public static readonly PromptKey DownedOf = new("RWAI_PromptDownedOf", "{0} ({1}) was downed by {2}");
        public static readonly PromptKey DownedBy = new("RWAI_PromptDownedBy", "{0} ({1}) was downed at the hands of {2}");
        public static readonly PromptKey DownedOfBy = new("RWAI_PromptDownedOfBy", "{0} ({1}) was downed by {2} at the hands of {3}");
        public static readonly PromptKey Mental = new("RWAI_PromptMental", "{0} went into {1}");
        public static readonly PromptKey MentalAgainst = new("RWAI_PromptMentalAgainst", "{0} went into {1} against {2}");
        public static readonly PromptKey MentalReason = new("RWAI_PromptMentalReason", "{0} went into {1} ({2})");
        public static readonly PromptKey MentalAgainstReason = new("RWAI_PromptMentalAgainstReason", "{0} went into {1} against {2} ({3})");
        public static readonly PromptKey IncidentBy = new("RWAI_PromptIncidentBy", "{0} by {1}");
        public static readonly PromptKey IncidentPoints = new("RWAI_PromptIncidentPoints", "{0}, {1} points");
        public static readonly PromptKey IncidentByPoints = new("RWAI_PromptIncidentByPoints", "{0} by {1}, {2} points");
        public static readonly PromptKey TaleKiller = new("RWAI_PromptTaleKiller", "killer {0}");
        public static readonly PromptKey TaleVictim = new("RWAI_PromptTaleVictim", "victim {0}");
        public static readonly PromptKey TaleColonist = new("RWAI_PromptTaleColonist", "colonist {0}");
        public static readonly PromptKey TaleAnimal = new("RWAI_PromptTaleAnimal", "animal {0}");
        public static readonly PromptKey TalePrisoner = new("RWAI_PromptTalePrisoner", "prisoner {0}");
        public static readonly PromptKey TaleOrganizer = new("RWAI_PromptTaleOrganizer", "organizer {0}");
        public static readonly PromptKey TaleSeller = new("RWAI_PromptTaleSeller", "seller {0}");
        public static readonly PromptKey TaleHuman = new("RWAI_PromptTaleHuman", "person {0}");
        public static readonly PromptKey TaleHealer = new("RWAI_PromptTaleHealer", "healer {0}");
        public static readonly PromptKey TaleCorpse = new("RWAI_PromptTaleCorpse", "corpse {0}");
        public static readonly PromptKey TaleChild = new("RWAI_PromptTaleChild", "child {0}");
        public static readonly PromptKey TaleAttender = new("RWAI_PromptTaleAttender", "attender {0}");
        public static readonly PromptKey Interaction = new("RWAI_PromptInteraction", "{0}: {1}");
        public static readonly PromptKey InteractionWith = new("RWAI_PromptInteractionWith", "{0}: {1} with {2}");
        public static readonly PromptKey InteractionOutcome = new("RWAI_PromptInteractionOutcome", "{0} ({1})");
        public static readonly PromptKey OutcomeSocialFightStarted = new("RWAI_PromptOutcomeSocialFightStarted", "a social fight started");
        public static readonly PromptKey OutcomeRomanceAccepted = new("RWAI_PromptOutcomeRomanceAccepted", "the romance was accepted");
        public static readonly PromptKey OutcomeRomanceRejected = new("RWAI_PromptOutcomeRomanceRejected", "the romance was rejected");
        public static readonly PromptKey OutcomeProposalAccepted = new("RWAI_PromptOutcomeProposalAccepted", "the marriage proposal was accepted");
        public static readonly PromptKey OutcomeProposalRejected = new("RWAI_PromptOutcomeProposalRejected", "the marriage proposal was rejected");
        public static readonly PromptKey OutcomeProposalBrokeUp = new("RWAI_PromptOutcomeProposalBrokeUp", "the marriage proposal was rejected, and they broke up");
        public static readonly PromptKey OutcomeRecruitAccepted = new("RWAI_PromptOutcomeRecruitAccepted", "the prisoner agreed to join");
        public static readonly PromptKey OutcomeRecruitRejected = new("RWAI_PromptOutcomeRecruitRejected", "the prisoner refused to join");
        public static readonly PromptKey OutcomeConvertSuccess = new("RWAI_PromptOutcomeConvertSuccess", "the conversion succeeded");
        public static readonly PromptKey OutcomeConvertFail = new("RWAI_PromptOutcomeConvertFail", "the conversion failed");
        public static readonly PromptKey OutcomeConvertResentment = new("RWAI_PromptOutcomeConvertResentment", "the conversion failed and left resentment");
        public static readonly PromptKey OutcomeConvertFight = new("RWAI_PromptOutcomeConvertFight", "the conversion failed and came to blows");
        public static readonly PromptKey Thought = new("RWAI_PromptThought", "{0} felt: {1} ({2} mood)");
        public static readonly PromptKey ThoughtAbout = new("RWAI_PromptThoughtAbout", "{0} felt: {1} ({2} mood) about {3}");
        public static readonly PromptKey ConvTalked = new("RWAI_PromptConvTalked", "{0} talked ({1})");
        public static readonly PromptKey ConvTalkedAbout = new("RWAI_PromptConvTalkedAbout", "{0} talked ({1}) about {2}");
        public static readonly PromptKey ConvOverheard = new("RWAI_PromptConvOverheard", "overheard {0} ({1})");
        public static readonly PromptKey ConvOverheardAbout = new("RWAI_PromptConvOverheardAbout", "overheard {0} ({1}) about {2}");
        public static readonly PromptKey ConvDeepTalk = new("RWAI_PromptConvDeepTalk", "deep talk");
        public static readonly PromptKey ConvSlight = new("RWAI_PromptConvSlight", "slight");
        public static readonly PromptKey ConvInsult = new("RWAI_PromptConvInsult", "insult");
        public static readonly PromptKey ConvKindWords = new("RWAI_PromptConvKindWords", "kind words");
        public static readonly PromptKey ConvChitchat = new("RWAI_PromptConvChitchat", "chitchat");
        public static readonly PromptKey ConvSpoke = new("RWAI_PromptConvSpoke", "{0} spoke aloud ({1})");
        public static readonly PromptKey ConvRomance = new("RWAI_PromptConvRomance", "romance attempt");
        public static readonly PromptKey ConvProposal = new("RWAI_PromptConvProposal", "marriage proposal");
        public static readonly PromptKey ConvBreakup = new("RWAI_PromptConvBreakup", "talk of breaking up");
        public static readonly PromptKey ConvRecruit = new("RWAI_PromptConvRecruit", "recruitment talk");
        public static readonly PromptKey ConvFightAftermath = new("RWAI_PromptConvFightAftermath", "talk after a fist fight");
        public static readonly PromptKey ConvMentalBreak = new("RWAI_PromptConvMentalBreak", "words during a mental break");
        public static readonly PromptKey OutcomeBrokeUp = new("RWAI_PromptOutcomeBrokeUp", "they broke up");
        public static readonly PromptKey OutcomeTalkedOut = new("RWAI_PromptOutcomeTalkedOut", "they talked it through and stayed together");
        public static readonly PromptKey OutcomeResistanceBroken = new("RWAI_PromptOutcomeResistanceBroken", "the prisoner's resistance gave way");
        public static readonly PromptKey OutcomeResistanceWorn = new("RWAI_PromptOutcomeResistanceWorn", "the prisoner still refused, less firmly");
        public static readonly PromptKey ConvPlace = new("RWAI_PromptConvPlace", "{0}, {1}");
        public static readonly PromptKey ConvColdShoulder = new("RWAI_PromptConvColdShoulder", "{0}; it ended in a cold shoulder");
        public static readonly PromptKey ConvSocialFight = new("RWAI_PromptConvSocialFight", "{0}; it came to blows");
        public static readonly PromptKey ConvSaid = new("RWAI_PromptConvSaid", "{0}: \"{1}\"");
        public static readonly PromptKey ConvThought = new("RWAI_PromptConvThought", "{0} thought: *{1}*");
        public static readonly PromptKey ConvLines = new("RWAI_PromptConvLines", "{0}: {1}");
        public static readonly PromptKey AnchorsState = new("RWAI_PromptAnchorsState", "Current state:");
        public static readonly PromptKey AnchorsMemories = new("RWAI_PromptAnchorsMemories", "Top memories, most salient first:");
        public static readonly PromptKey AnchorsRecent = new("RWAI_PromptAnchorsRecent", "Recent events, newest first:");
        public static readonly PromptKey AnchorsNone = new("RWAI_PromptAnchorsNone", "none recorded");
        public static readonly PromptKey StateMemory = new("RWAI_PromptStateMemory", "Memory: {0}");
        public static readonly PromptKey StateOrigin = new("RWAI_PromptStateOrigin", "Origin: {0}");
        public static readonly PromptKey StatePersona = new("RWAI_PromptStatePersona", "Persona: {0}");
        public static readonly PromptKey PersonaLine = new("RWAI_PromptPersonaLine", "{0}, {1}, {2}; wants {3}; fears {4}; habit when able: {5}");
        public static readonly PromptKey StateSaga = new("RWAI_PromptStateSaga", "Saga: {0}");
        public static readonly PromptKey StateNotes = new("RWAI_PromptStateNotes", "The player's notes: {0}");
    }

    // Every key in the catalogue, for the checks that keep the keyed files and this table together.
    public static IReadOnlyList<PromptKey> All { get; } =
    [
        Artworks.ArtShort,
        Artworks.Art,
        Artworks.ArtTale,
        Artworks.ArtTaskTale,
        Artworks.ArtTask,
        Artworks.ArtAuthor,
        Artworks.ArtTaskArtist,
        Artworks.ArtTaskNamedTale,
        Artworks.ArtTaskNamed,
        Artworks.ArtDeceased,
        Artworks.ArtTaskDeceased,
        Books.Book,
        Books.BookEffects,
        Books.BookQuest,
        Books.BookTask,
        Epitaphs.Epitaph,
        Epitaphs.EpitaphDeath,
        Epitaphs.EpitaphTask,
        Relics.Relic,
        Relics.RelicIdeo,
        Relics.RelicScripture,
        Relics.RelicTask,
        Relics.RelicTaskCanon,
        Relics.RelicTaskDeities,
        Consolidation.Consolidate,
        Storytelling.Storyteller,
        Storytelling.Origin,
        Storytelling.OriginAdult,
        Storytelling.OriginChild,
        Storytelling.OriginBirth,
        Storytelling.OriginEncounter,
        Storytelling.OriginAdultMet,
        Storytelling.OriginChildMet,
        Storytelling.OriginClose,
        Storytelling.OriginMadeEncounter,
        Storytelling.OriginMade,
        Storytelling.Split,
        Storytelling.SplitChildhood,
        Storytelling.SplitChild,
        Storytelling.SplitOpen,
        Storytelling.SplitAdulthood,
        Storytelling.PersonaSystem,
        Storytelling.PersonaWho,
        Storytelling.PersonaWhoAge,
        Storytelling.Persona,
        Storytelling.PersonaUntraited,
        Storytelling.Saga,
        Storytelling.SagaRoom,
        Storytelling.SagaFull,
        Storytelling.MomentReason,
        Talk.ConverseSystem,
        Talk.ConverseFieldTopics,
        Talk.ConverseFieldInteraction,
        Talk.ConverseFieldInteractionGroup,
        Talk.ConverseFieldInteractionAlone,
        Talk.ConverseFieldInteractionRemark,
        Talk.ConverseFieldInteractionRemarkPair,
        Talk.ConverseFieldChanges,
        Talk.ConverseFieldEscalation,
        Talk.ConverseFieldKnows,
        Talk.ConverseFieldGist,
        Talk.ConverseAboutSide,
        Talk.ConverseAboutDid,
        Talk.ConverseCard,
        Talk.ConverseCardBare,
        Talk.ConverseAbout,
        Talk.ConverseAboutGender,
        Talk.ConverseScene,
        Talk.ConverseShared,
        Talk.ConverseSituation,
        Talk.ConverseImpression,
        Talk.ConverseSeed,
        Talk.ConverseSaw,
        Talk.ConverseHeard,
        Talk.ConverseFelt,
        Talk.ConverseHearing,
        Talk.ConverseTopicsHead,
        Talk.ConverseTalkedHead,
        Talk.ConverseTalkedItem,
        Talk.ConverseTopic,
        Talk.ConverseTopicBare,
        Talk.ConverseEndingBlows,
        Talk.ConverseEndingRomanceAccepted,
        Talk.ConverseEndingRomanceRebuffed,
        Talk.ConverseEndingProposalAccepted,
        Talk.ConverseEndingProposalRejected,
        Talk.ConverseEndingBrokeUp,
        Talk.ConverseEndingTalkedOut,
        Talk.ConverseEndingRecruited,
        Talk.ConverseEndingResistanceBroken,
        Talk.ConverseEndingResistanceWorn,
        Talk.ConverseNone,
        Talk.ConverseColdShoulder,
        Talk.ConverseEscalationsHead,
        Talk.ConverseSocialFight,
        Translations.Translate,
        Translations.TranslateNames,
        Translations.TranslateLost,
        Translations.TranslateExtra,
        Translations.TranslateGlossed,
        Replies.JsonOnly,
        Replies.Retry,
        Lists.ListAnd,
        Lists.ListComma,
        Grounding.EventTime,
        Grounding.KindNote,
        Grounding.KindArt,
        Grounding.KindLetter,
        Grounding.KindMessage,
        Grounding.KindDeath,
        Grounding.KindCarriedOff,
        Grounding.CarriedOff,
        Grounding.CarriedOffOf,
        Grounding.KindDowned,
        Grounding.KindMentalState,
        Grounding.KindIncident,
        Grounding.KindTale,
        Grounding.KindInteraction,
        Grounding.KindThought,
        Grounding.KindConversation,
        Grounding.RoleSubject,
        Grounding.RoleDoer,
        Grounding.RoleVictim,
        Grounding.RoleWitness,
        Grounding.RoleHeard,
        Grounding.EventSalience,
        Grounding.EventLine,
        Grounding.EventLineNoted,
        Grounding.EventNotes,
        Grounding.MemoryNote,
        Grounding.MemoryNoteReason,
        Grounding.DecayFleeting,
        Grounding.DecayOrdinary,
        Grounding.DecayLasting,
        Grounding.DecayPermanent,
        Grounding.ArtDescribed,
        Grounding.Labelled,
        Grounding.Death,
        Grounding.DeathOf,
        Grounding.DeathBy,
        Grounding.DeathOfBy,
        Grounding.Downed,
        Grounding.DownedOf,
        Grounding.DownedBy,
        Grounding.DownedOfBy,
        Grounding.Mental,
        Grounding.MentalAgainst,
        Grounding.MentalReason,
        Grounding.MentalAgainstReason,
        Grounding.IncidentBy,
        Grounding.IncidentPoints,
        Grounding.IncidentByPoints,
        Grounding.TaleKiller,
        Grounding.TaleVictim,
        Grounding.TaleColonist,
        Grounding.TaleAnimal,
        Grounding.TalePrisoner,
        Grounding.TaleOrganizer,
        Grounding.TaleSeller,
        Grounding.TaleHuman,
        Grounding.TaleHealer,
        Grounding.TaleCorpse,
        Grounding.TaleChild,
        Grounding.TaleAttender,
        Grounding.Interaction,
        Grounding.InteractionWith,
        Grounding.InteractionOutcome,
        Grounding.OutcomeSocialFightStarted,
        Grounding.OutcomeRomanceAccepted,
        Grounding.OutcomeRomanceRejected,
        Grounding.OutcomeProposalAccepted,
        Grounding.OutcomeProposalRejected,
        Grounding.OutcomeProposalBrokeUp,
        Grounding.OutcomeRecruitAccepted,
        Grounding.OutcomeRecruitRejected,
        Grounding.OutcomeConvertSuccess,
        Grounding.OutcomeConvertFail,
        Grounding.OutcomeConvertResentment,
        Grounding.OutcomeConvertFight,
        Grounding.Thought,
        Grounding.ThoughtAbout,
        Grounding.ConvTalked,
        Grounding.ConvTalkedAbout,
        Grounding.ConvOverheard,
        Grounding.ConvOverheardAbout,
        Grounding.ConvDeepTalk,
        Grounding.ConvSlight,
        Grounding.ConvInsult,
        Grounding.ConvKindWords,
        Grounding.ConvChitchat,
        Grounding.ConvSpoke,
        Grounding.ConvRomance,
        Grounding.ConvProposal,
        Grounding.ConvBreakup,
        Grounding.ConvRecruit,
        Grounding.ConvFightAftermath,
        Grounding.ConvMentalBreak,
        Grounding.OutcomeBrokeUp,
        Grounding.OutcomeTalkedOut,
        Grounding.OutcomeResistanceBroken,
        Grounding.OutcomeResistanceWorn,
        Grounding.ConvPlace,
        Grounding.ConvColdShoulder,
        Grounding.ConvSocialFight,
        Grounding.ConvSaid,
        Grounding.ConvThought,
        Grounding.ConvLines,
        Grounding.AnchorsState,
        Grounding.AnchorsMemories,
        Grounding.AnchorsRecent,
        Grounding.AnchorsNone,
        Grounding.StateMemory,
        Grounding.StateOrigin,
        Grounding.StatePersona,
        Grounding.PersonaLine,
        Grounding.StateSaga,
        Grounding.StateNotes,
    ];
}
