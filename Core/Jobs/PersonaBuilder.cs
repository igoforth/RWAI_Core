using System.Text.Json.Nodes;
using AICore.Ledger;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Jobs;

// write_persona: how the pawn acts and speaks, invented from the origin and the traits with two or three wants and
// fears, a habit, each judged for whom the pawn would tell it, and a secret. It has its own system text (not the
// storyteller's) and a prompt that is only the card ("Radya (male, 33): Masochist, Too smart and Recluse.") with the
// origin under it; the local sampler keeps its production settings, since the persona is invented, not narrated. The
// reply's words and phrases are cased as the language writes a character sheet (PhraseCase).
public sealed class PersonaBuilder : IJobBuilder
{
    public const string RequestName = "write_persona";

    public const int MinItems = 2;

    // the three words, the seven phrases at most (each with its JSON and openness word) and the secret
    public const int Tokens = 3 * FixedShapes.MaxWordChars + (2 * ProfileLimits.MaxPersonaItems + 2) * (FixedShapes.MaxPhraseChars + 12) + 60;

    private static readonly string[] Words = ["temperament", "speech", "outlook"];
    private static readonly string[] Lists = ["wants", "fears"];

    public StructuredRequest Build(Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var persona = (Job.Persona)job;
        return new StructuredRequest(RequestName, Prompts.Text(Prompts.Storytelling.PersonaSystem), Prompt(persona), FixedShapes.Persona, context.Language, null, Tokens, StructuredRequest.DefaultTimeout);
    }

    public static string Prompt(Job.Persona job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var facts = job.Facts;
        var gender = JobText.Fact(facts.Gender);
        var who = gender is null ? Prompts.Text(Prompts.Storytelling.PersonaWhoAge, facts.Age) : Prompts.Text(Prompts.Storytelling.PersonaWho, gender, facts.Age);
        var traits = JobText.Labels(facts.Traits);
        return traits.Count > 0
            ? Prompts.Text(Prompts.Storytelling.Persona, facts.Name, who, Prompts.ListAnd(traits), job.Background.Trim())
            : Prompts.Text(Prompts.Storytelling.PersonaUntraited, facts.Name, who, job.Background.Trim());
    }

    public JobResult Parse(string reply, Job job, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(context);
        var persona = (Job.Persona)job;
        return new JobResult.Persona(persona.Pawn, ParseReply(reply, PhraseCase.KnownNames(persona.Facts.Name, persona.Background), context.Language));
    }

    // The persona with its words lowered as the language does and each phrase opened as a character sheet lists it
    // (its first letter lowered unless it opens with a known name, its closing full stop dropped).
    public static Persona ParseReply(string reply, IReadOnlySet<string> names, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(names);
        var data = JobText.Reply(reply, RequestName);
        var words = Words.Select(slot => Word(data, slot, language)).ToArray();
        var lists = Lists.Select(slot => Phrases(data, slot, names, language)).ToArray();
        var habit = Phrase(data["habit"], "habit", names, language);
        var secret = PhraseCase.Phrase(JobText.Text(data, "secret", FixedShapes.MaxPhraseChars, null, RequestName), names, language);
        return new Persona(words[0], words[1], words[2], lists[0], lists[1], habit, secret);
    }

    // One of the persona's words, lowered as the language does it; the prompt asks for adjectives, and a script without
    // case is left as it is.
    private static string Word(JsonObject data, string slot, SupportedLanguage language)
    {
        var word = JobText.Value(data, slot);
        if (word is null || !JobText.IsWord(word)) throw new StructuredReplyException($"reply to {RequestName}: {slot} is not a single word");
        return PhraseCase.Lower(word, language);
    }

    private static EquatableList<PersonaPhrase> Phrases(JsonObject data, string slot, IReadOnlySet<string> names, SupportedLanguage language)
    {
        if (data[slot] is not JsonArray items || items.Count == 0) throw new StructuredReplyException($"reply to {RequestName} has no {slot}");
        return new(items.Take(ProfileLimits.MaxPersonaItems).Select(item => Phrase(item, slot, names, language)));
    }

    // One phrase of the reply and its openness word (null for a word the reply should not hold).
    private static PersonaPhrase Phrase(JsonNode? item, string slot, IReadOnlySet<string> names, SupportedLanguage language)
    {
        if (item is not JsonObject phrase) throw new StructuredReplyException($"reply to {RequestName}: {slot} is not a phrase");
        var text = PhraseCase.Phrase(JobText.Text(phrase, "text", FixedShapes.MaxPhraseChars, null, RequestName), names, language);
        return new PersonaPhrase(text, MemoryOpennessRules.Parse(JobText.Value(phrase, "open")));
    }
}
