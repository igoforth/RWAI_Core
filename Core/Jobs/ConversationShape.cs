using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AICore.Conversations;
using AICore.Providers;

namespace AICore.Jobs;

// The shape of a conversation's reply, in the order the fields are written: the ids taken up (only when the prompt lists
// any), the interaction, the changes (only when sides are offered), the escalation (only when there is a choice of
// it), what each asked pair learned (only when asked), then the gist. The interaction, the changes and the knowledge
// are written out by hand on both sides: the grammar spends the budget in counted units of UnitChars so the lines
// together never pass it and opens aloud with the first speaker, while the schema bounds the count, each line and the
// speakers by name and leaves the sum and the first speaker to the parser; a change is a reaction with its own
// opinion range; a fact or an impression closes on a sentence mark.
public static class ConversationShape
{
    // The grammar spends the budget in units of this many characters, a line's length rounded up to whole units; in a
    // language written mostly in an unspaced script a unit is as many of its characters as weigh about the same.
    public const int UnitChars = 20;

    public const int KnowsMin = AcquaintanceLimits.MinChars;

    // A line is spoken, between double quotes, or an unspoken thought, between asterisks.
    public const char SpokenMark = '"';
    public const char ThoughtMark = '*';

    // A fact or an impression closes on one of these: the Latin marks, the ellipsis, and the full-width and Arabic ones.
    public const string KnowsEnds = ".!?…。！？؟";

    public static ReplyShape Build(ConversationFacts facts, SupportedLanguage language)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var fields = new List<(string, ReplyShape)>();
        if (facts.ItemIds.Count > 0) fields.Add(("topics", ReplyShape.Custom(TopicsSchema(facts), TopicsGrammar(facts), "topics")));
        fields.Add(("interaction", ReplyShape.Custom(InteractionSchema(facts), InteractionGrammar(facts, language), "interaction")));
        if (facts.Trigger.Sides.Count > 0) fields.Add(("changes", ReplyShape.Custom(ChangesSchema(facts), ChangesGrammar(facts), "changes")));
        if (facts.AsksEscalation) fields.Add(("escalation", ReplyShape.Enum(facts.Escalations)));
        if (facts.Knows.Count > 0) fields.Add(("knows", ReplyShape.Custom(KnowsSchema(facts), KnowsGrammar(facts), "knows")));
        fields.Add(("gist", ReplyShape.Str(Gist.Min, Gist.Max)));
        return ReplyShape.Obj(fields);
    }

    // The characters of the language one grammar unit holds: about UnitChars characters' weight.
    public static int UnitCharsFor(SupportedLanguage language)
    {
        var weight = SituationText.Stated(1000, language) == 1000 ? 1.0 : SituationText.UnspacedWeight;
        return Math.Max(1, (int)Math.Round(UnitChars / weight, MidpointRounding.ToEven));
    }

    // A line as spoken, "…", or as a thought, *…*, of 1 to maxChars characters inside its marks.
    public static string LinePattern(int maxChars)
    {
        var inner = CharClass.Line.Pattern + Repeat(1, maxChars);
        return "^(\"" + inner + "\"|\\*" + inner + "\\*)$";
    }

    // A knows text: KnowsMin to maxChars characters in the gist's class, closed by a sentence's mark.
    public static string KnowsPattern(int maxChars) => "^" + CharClass.Text.Pattern + Repeat(KnowsMin - 1, maxChars - 1) + "[" + KnowsEnds + "]$";

    private static JsonObject Closed(IEnumerable<(string Key, JsonNode Value)> properties)
    {
        var body = new JsonObject();
        var required = new JsonArray();
        foreach (var (key, value) in properties)
        {
            body[key] = value;
            required.Add(key);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = body, ["required"] = required, ["additionalProperties"] = false };
    }

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);

    private static JsonObject TopicsSchema(ConversationFacts facts) =>
        new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = Strings(facts.ItemIds) }, ["maxItems"] = facts.ItemIds.Count };

    private static JsonObject InteractionSchema(ConversationFacts facts)
    {
        var line = Closed(
        [
            ("pawn", new JsonObject { ["type"] = "string", ["enum"] = Strings(facts.Labels) }),
            ("line", new JsonObject { ["type"] = "string", ["pattern"] = LinePattern(facts.Job.Lines.Budget) }),
        ]);
        return new JsonObject { ["type"] = "array", ["minItems"] = facts.Job.Lines.Min, ["maxItems"] = facts.Job.Lines.Max, ["items"] = line };
    }

    private static JsonObject ChangesSchema(ConversationFacts facts) =>
        Closed(facts.Trigger.Sides.Select(side =>
        {
            var choices = side.Thoughts.Select(Change).ToList();
            return (facts.SideKey(side), choices.Count == 1 ? choices[0] : new JsonObject { ["anyOf"] = new JsonArray([.. choices]) });
        }));

    private static JsonNode Change(ThoughtRange thought)
    {
        var opinion = thought.Min == thought.Max
            ? new JsonObject { ["type"] = "integer", ["const"] = thought.Min }
            : new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray([.. Opinions(thought).Select(v => (JsonNode)JsonValue.Create(v))]) };
        return Closed([("reaction", new JsonObject { ["type"] = "string", ["const"] = ConversationFacts.Tag(thought) }), ("opinion", opinion)]);
    }

    private static JsonObject KnowsSchema(ConversationFacts facts) =>
        Closed(facts.Knows.Select(ask => (facts.KnowsKey(ask), (JsonNode)Closed(
        [
            ("learned", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["pattern"] = KnowsPattern(AcquaintanceLimits.FactChars) }, ["maxItems"] = 1 }),
            ("impression", new JsonObject { ["type"] = "string", ["pattern"] = KnowsPattern(AcquaintanceLimits.ImpressionChars) }),
        ]))));

    private static IEnumerable<int> Opinions(ThoughtRange thought) => Enumerable.Range(thought.Min, thought.Max - thought.Min + 1);

    private static string Choice(IEnumerable<string> jsonValues) => string.Join(" | ", jsonValues.Select(GrammarWriter.Literal));

    private static string Json(string value) => ReplyShape.Json(JsonValue.Create(value));

    private static string Json(int value) => value.ToString(CultureInfo.InvariantCulture);

    // Each listed id at most as many times as there are ids, which is as many as the schema's maxItems allows.
    private static string TopicsGrammar(ConversationFacts facts)
    {
        var nested = "u";
        for (var i = 1; i < facts.ItemIds.Count; i++) nested = "u ( \",\" " + nested + " )?";
        return "topics ::= \"[\" ( " + nested + " )? \"]\"\n" + "u ::= " + Choice(facts.ItemIds.Select(Json)) + "\n";
    }

    private static string ChangesGrammar(ConversationFacts facts)
    {
        var rules = new StringBuilder("changes ::= \"{\" ");
        rules.Append(string.Join(" \",\" ", facts.Trigger.Sides.Select((_, i) => "s" + I(i)))).Append(" \"}\"\n");
        for (var i = 0; i < facts.Trigger.Sides.Count; i++)
        {
            var side = facts.Trigger.Sides[i];
            var alternatives = side.Thoughts.Select((thought, j) =>
                GrammarWriter.Literal(Json(facts.SideKey(side)) + ":{\"reaction\":" + Json(ConversationFacts.Tag(thought)) + ",\"opinion\":") + " o" + I(i) + "-" + I(j) + " \"}\"");
            rules.Append('s').Append(I(i)).Append(" ::= ").Append(string.Join(" | ", alternatives)).Append('\n');
            for (var j = 0; j < side.Thoughts.Count; j++)
                rules.Append('o').Append(I(i)).Append('-').Append(I(j)).Append(" ::= ").Append(Choice(Opinions(side.Thoughts[j]).Select(Json))).Append('\n');
        }
        return rules.ToString();
    }

    private static string KnowsGrammar(ConversationFacts facts)
    {
        var rules = new StringBuilder("knows ::= \"{\" ");
        rules.Append(string.Join(" \",\" ", facts.Knows.Select((_, i) => "k" + I(i)))).Append(" \"}\"\n");
        for (var i = 0; i < facts.Knows.Count; i++)
        {
            rules.Append('k').Append(I(i)).Append(" ::= ").Append(GrammarWriter.Literal(Json(facts.KnowsKey(facts.Knows[i])) + ":{\"learned\":["))
                .Append(" learned ").Append(GrammarWriter.Literal("],\"impression\":\"")).Append(" impression ").Append(GrammarWriter.Literal("\"}")).Append('\n');
        }
        rules.Append("learned ::= ( \"\\\"\" char").Append(Repeat(KnowsMin - 1, AcquaintanceLimits.FactChars - 1)).Append(" kend \"\\\"\" )?\n");
        rules.Append("impression ::= char").Append(Repeat(KnowsMin - 1, AcquaintanceLimits.ImpressionChars - 1)).Append(" kend\n");
        rules.Append("kend ::= [").Append(KnowsEnds).Append("]\n");
        rules.Append("char ::= ").Append(CharClass.Text.Pattern).Append('\n');
        return rules.ToString();
    }

    // The lines, counted: the initiator's line first (sp0), said aloud (f<n>), then any speaker's (spk), each spoken
    // ("…", written inside the JSON string as \"…\") or a thought (*…*, l<n>). Each line's text falls in exactly one
    // bucket t<n> of up to n units, which spends n units. r-<u>-<k>-<m> is what may follow with u units and k lines left
    // and m of them still required, so the lines together never pass the budget's whole units, never number more than
    // Max and never fewer than Min. The opening line is spoken here and not in the schema: a small model under the
    // grammar takes the asterisk over the escaped quote at every line's first character unless the talk opens aloud,
    // after which it follows the pattern it started; the hosted models choose freely and the parser takes either.
    private static string InteractionGrammar(ConversationFacts facts, SupportedLanguage language)
    {
        var bounds = facts.Job.Lines;
        var unit = UnitCharsFor(language);
        var units = SituationText.Stated(bounds.Budget, language) / unit;
        var rules = new StringBuilder("interaction ::= \"[\" lines \"]\"\n");
        for (var n = 1; n <= units; n++) rules.Append('t').Append(I(n)).Append(" ::= lc").Append(Repeat((n - 1) * unit + 1, n * unit)).Append('\n');
        for (var n = 1; n <= units; n++) rules.Append('f').Append(I(n)).Append(" ::= sq t").Append(I(n)).Append(" sq\n");
        for (var n = 1; n <= units; n++) rules.Append('l').Append(I(n)).Append(" ::= f").Append(I(n)).Append(" | st t").Append(I(n)).Append(" st\n");
        for (var i = 0; i < facts.Labels.Count; i++)
            rules.Append("sp").Append(I(i)).Append(" ::= ").Append(GrammarWriter.Literal("{\"pawn\":" + Json(facts.Labels[i]) + ",\"line\":\"")).Append('\n');
        rules.Append("spk ::= ").Append(string.Join(" | ", facts.Labels.Select((_, i) => "sp" + I(i)))).Append('\n');
        rules.Append("sq ::= ").Append(GrammarWriter.Literal("\\\"")).Append('\n');
        rules.Append("st ::= ").Append(GrammarWriter.Literal(ThoughtMark.ToString())).Append('\n');
        rules.Append("q ::= ").Append(GrammarWriter.Literal("\"}")).Append('\n');
        var states = new List<(int Left, int Lines, int Required)>();
        rules.Append("lines ::= sp0 ( ").Append(Alternatives(states, units, bounds.Max, bounds.Min, "f")).Append(" )\n");
        for (var next = 0; next < states.Count; next++)
        {
            var (left, lines, required) = states[next];
            rules.Append("r-").Append(I(left)).Append('-').Append(I(lines)).Append('-').Append(I(required))
                .Append(" ::= ( \",\" spk ( ").Append(Alternatives(states, left, lines, required, "l")).Append(" ) )").Append(required == 0 ? "?" : "").Append('\n');
        }
        rules.Append("lc ::= ").Append(CharClass.Line.Pattern).Append('\n');
        return rules.ToString();
    }

    // What one line may spend with left units, lines lines and required of them still to come, and what follows it.
    private static string Alternatives(List<(int Left, int Lines, int Required)> states, int left, int lines, int required, string line)
    {
        var after = Math.Max(0, required - 1);
        var parts = new List<string>();
        for (var spent = 1; spent <= left - after; spent++)
        {
            var follow = (Left: left - spent, Lines: lines - 1, Required: after);
            if (follow.Left >= 1 && follow.Lines >= 1)
            {
                if (!states.Contains(follow)) states.Add(follow);
                parts.Add($"{line}{I(spent)} q r-{I(follow.Left)}-{I(follow.Lines)}-{I(follow.Required)}");
            }
            else parts.Add($"{line}{I(spent)} q");
        }
        return string.Join(" | ", parts);
    }

    private static string Repeat(int min, int max) => string.Create(CultureInfo.InvariantCulture, $"{{{min},{max}}}");

    private static string I(int i) => i.ToString(CultureInfo.InvariantCulture);
}
