using System.Text.Json;
using AICore.Conversations;
using AICore.Ledger;
using AICore.Profiles;

namespace AICore.Tests;

public class AcquaintanceTests
{
    private const SupportedLanguage En = SupportedLanguage.English;
    private const SupportedLanguage De = SupportedLanguage.German;

    private static string Same(string text) => text;

    private static int? Unscored(long seq) => null;

    private static KnowsLearned Learned(string? fact, string? impression = null) => new(0, 1, fact, impression);

    [Fact]
    public void A_first_talk_writes_the_fact_and_the_impression_with_the_job_s_language_and_tick()
    {
        var row = AcquaintanceRules.Merge(null, Learned("Bo means to plant barley come spring.", "Proud, but he listens."), 40, 1_000, De, Same, Unscored);

        Assert.NotNull(row);
        Assert.Equal([new KnownFact("Bo means to plant barley come spring.", 40, De)], row.Facts);
        Assert.Equal(("Proud, but he listens.", (SupportedLanguage?)De, 1_000L), (row.Impression, row.ImpressionLanguage, row.Tick));
    }

    [Fact]
    public void Nothing_learned_changes_nothing_and_an_impression_alone_keeps_the_facts()
    {
        var start = new Acquaintance([new KnownFact("Bo was a miner.", 3, En)], "Quiet.", En, 10);

        Assert.Null(AcquaintanceRules.Merge(start, Learned(null, null), 40, 20, En, Same, Unscored));
        Assert.Null(AcquaintanceRules.Merge(start, Learned("  ", "ok"), 40, 20, En, Same, Unscored));
        var next = AcquaintanceRules.Merge(start, Learned(null, "Quiet, and kind with it."), 40, 20, En, Same, Unscored);
        Assert.Equal(start.Facts, next!.Facts);
        Assert.Equal(("Quiet, and kind with it.", 20L), (next.Impression, next.Tick));
    }

    [Fact]
    public void A_fact_told_again_is_not_learned_twice()
    {
        var start = new Acquaintance([new KnownFact("Bo means to plant barley in the east field.", 3, En)], "Quiet.", En, 10);

        var next = AcquaintanceRules.Merge(start, Learned("Bo means to plant barley in the east field!"), 40, 20, En, Same, Unscored);

        Assert.Null(next);
        Assert.True(AcquaintanceRules.Similarity("Bo means to plant barley in the east field.", "bo means to plant barley in the east field") >= AcquaintanceLimits.SameFact);
        Assert.True(AcquaintanceRules.Similarity("Bo was a miner for thirty years.", "Bo fears the dark since the collapse.") < AcquaintanceLimits.SameFact);
    }

    // the lab's gpt-6-luna chain: talk 4 learned again what talk 2 had, in a few more words
    [Theory]
    [InlineData("Rook wants someone to come home to after a hunt.", "Rook wants her as someone to come home to after a hunt.", true)]
    [InlineData("She wants an orchard of her own.", "Tamsin fears marriage would tie her down before she has a place of her own.", false)]
    [InlineData("Rook's older brother died in a raid during their first year on the rim.", "Tamsin's mother died of plague the week the roads closed.", false)]
    public void A_paraphrase_of_a_known_fact_is_a_repeat_and_a_new_fact_is_not(string known, string fact, bool repeats) =>
        Assert.Equal(repeats, AcquaintanceRules.Repeats(known, fact));

    [Fact]
    public void Placeholders_compare_by_their_key_whatever_name_they_stored()
    {
        Assert.Equal(1.0, AcquaintanceRules.Similarity("⟦pawn:7|Bo⟧ was a miner.", "⟦pawn:7|Bram⟧ was a miner."), 3);
    }

    [Fact]
    public void Past_the_cap_the_fact_from_the_lowest_scored_talk_goes_first_the_oldest_among_equals()
    {
        var facts = Enumerable.Range(1, AcquaintanceLimits.KnownFacts).Select(i => new KnownFact($"Fact number {i} about something different {new string((char)('a' + i), i)}.", i, En)).ToList();
        var start = new Acquaintance(facts, "Quiet.", En, 10);
        // the talk of seq 4 scored 1, the rest unscored (the middle of the scale); the new talk is seq 50
        var next = AcquaintanceRules.Merge(start, Learned("Bo's sister lives in the hills."), 50, 20, En, Same, seq => seq == 4 ? 1 : null);

        Assert.Equal(AcquaintanceLimits.KnownFacts, next!.Facts.Count);
        Assert.DoesNotContain(next.Facts, f => f.EventSeq == 4);
        Assert.Equal(50, next.Facts[^1].EventSeq);

        // all at the middle: the oldest goes
        var again = AcquaintanceRules.Merge(start, Learned("Bo's sister lives in the hills."), 50, 20, En, Same, Unscored);
        Assert.Equal([2L, 3, 4, 5, 6, 50], again!.Facts.Select(f => f.EventSeq));
    }

    [Fact]
    public void Texts_are_clipped_before_they_are_stored()
    {
        var stored = new List<string>();
        string Store(string text)
        {
            stored.Add(text);
            return "<" + text + ">";
        }

        var next = AcquaintanceRules.Merge(null, Learned(new string('f', 80) + " overflow words here.", new string('i', 120)), 40, 20, En, Store, Unscored);

        Assert.All(stored, s => Assert.True(s.Length <= AcquaintanceLimits.ImpressionChars));
        Assert.StartsWith("<", next!.Facts[0].Text, StringComparison.Ordinal);
        Assert.True(stored[0].Length <= AcquaintanceLimits.FactChars);
    }

    [Fact]
    public void Rows_round_trip_through_json_and_compare_by_value()
    {
        var row = new Acquaintance([new KnownFact("⟦pawn:7|Bo⟧ was a miner.", 3, De)], "Ruhig.", De, 10);

        var json = row.ToJson();
        Assert.Contains("\"impression_language\":\"German\"", json, StringComparison.Ordinal);
        Assert.Equal(row, Acquaintance.FromJson(json));
        Assert.Equal(Acquaintance.Empty, Acquaintance.FromJson("{}"));
        Assert.Null(Acquaintance.FromJson("not json"));
        Assert.Equal("12:7", Acquaintance.Key(12, 7));
        Assert.True(Acquaintance.TryKey("12:7", out var holder, out var other));
        Assert.Equal((12, 7), (holder, other));
        Assert.False(Acquaintance.TryKey("12", out _, out _));
    }

    [Fact]
    public void A_prompt_keeps_only_what_is_in_the_game_s_language()
    {
        var row = new Acquaintance([new KnownFact("Bo was a miner.", 3), new KnownFact("Bo war Bergmann.", 4, De)], "Ruhig.", De, 10);

        var english = row.InLanguage(En);
        Assert.Equal(["Bo was a miner."], english.Facts.Select(f => f.Text));
        Assert.Null(english.Impression);
        Assert.True(row.Mismatched(En));
        Assert.False(new Acquaintance([new KnownFact("Bo was a miner.", 3)], "Quiet.").Mismatched(En));
    }

    [Fact]
    public void Facts_are_shared_topic_items_labelled_with_the_listener()
    {
        var row = new Acquaintance([new KnownFact("Bo was a miner.", 3), new KnownFact(" ", 4)], "Quiet.");

        var item = Assert.Single(AcquaintanceText.FactItems(row, 12, "known of Bo "));
        Assert.Equal((TopicKind.Fact, "3@12", AcquaintanceLimits.FactBase, MemoryOpenness.Open, true, "known of Bo", "Bo was a miner."),
            (item.Kind, item.Key, item.Base, item.Openness, item.Shared, item.Label, item.Text));
        Assert.Equal("fact:3@12", item.Id);
    }

    [Theory]
    [InlineData(true, true, 2, 2)]
    [InlineData(true, true, 3, 4)]
    [InlineData(true, true, 5, 8)]
    [InlineData(false, true, 2, 0)]
    [InlineData(true, false, 2, 0)]
    [InlineData(true, true, 1, 0)]
    public void Knowledge_is_asked_on_a_hosted_provider_only_of_a_dyad_s_pairs_or_a_group_s_initiator_pairs(bool enabled, bool hosted, int speakers, int pairs) =>
        Assert.Equal(pairs, AcquaintanceRules.Asks(enabled, hosted, speakers).Count);

    // five gathered: the initiator and each other speaker both ways, never two others of one another
    [Fact]
    public void A_group_reads_and_asks_only_the_initiator_s_pairs()
    {
        var pairs = AcquaintanceRules.Pairs(5);

        Assert.Equal([(0, 1), (1, 0), (0, 2), (2, 0), (0, 3), (3, 0), (0, 4), (4, 0)], pairs.Select(p => (p.From, p.To)));
        Assert.All(pairs, p => Assert.True(p.From == 0 || p.To == 0));
        Assert.Equal(pairs, AcquaintanceRules.Asks(true, true, 5));
        Assert.Equal([(0, 1), (1, 0)], AcquaintanceRules.Pairs(2).Select(p => (p.From, p.To)));
        Assert.Empty(AcquaintanceRules.Pairs(1));
    }

    [Fact]
    public void A_translation_sends_what_is_in_another_language_and_writes_what_still_matches()
    {
        var rows = new Dictionary<int, Acquaintance>
        {
            [7] = new([new KnownFact("Bo war Bergmann.", 3, De), new KnownFact("Bo sings.", 4, En)], "Ruhig.", De, 10),
            [9] = new([new KnownFact("Cy hums.", 5, En)], "Kind.", En, 11),
        };

        var group = Assert.Single(AcquaintanceTranslation.Groups(rows, En));
        Assert.Equal(["acq.7.fact.0", "acq.7.impression"], group.Select(t => t.Key));
        Assert.Equal([TranslationKind.Fact, TranslationKind.Impression], group.Select(t => t.Kind));

        var answer = new Dictionary<string, string>(StringComparer.Ordinal) { ["acq.7.fact.0"] = "Bo was a miner.", ["acq.7.impression"] = "Quiet." };
        var changed = AcquaintanceTranslation.Apply(rows, group, answer, En, Same);
        var row = Assert.Single(changed).Value;
        Assert.Equal(new Acquaintance([new KnownFact("Bo was a miner.", 3, En), new KnownFact("Bo sings.", 4, En)], "Quiet.", En, 10), row);

        // a row changed since it was sent keeps what it has
        var moved = new Dictionary<int, Acquaintance> { [7] = rows[7] with { Impression = "Anders." } };
        Assert.Equal(["Bo was a miner."], AcquaintanceTranslation.Apply(moved, group, answer, En, Same)[7].Facts.Take(1).Select(f => f.Text));
        Assert.Equal("Anders.", AcquaintanceTranslation.Apply(moved, group, answer, En, Same)[7].Impression);
    }

    [Fact]
    public void The_wire_carries_impressions_and_asks_and_reads_back_only_what_was_asked()
    {
        var job = new Job.Conversation("c",
            new ConversationTrigger("interaction", "Chitchat", "chitchat", ConversationTier.C, 1, "Ada chats with Bo.", null, [], [ConversationEscalation.None]),
            [new ConversationSpeaker(412, "Ada", "female", 34, "card", ""), new ConversationSpeaker(977, "Bo", "male", 29, "card", "")],
            [], "", "", LineBounds.Dyad(300), [],
            Impressions: [new PairImpression(1, 0, "Sharp, but fair.")],
            Knows: [new KnowsAsk(0, 1), new KnowsAsk(1, 0)]);

        var json = JsonSerializer.Serialize(ConverseWire.Params(job, En), RpcJsonContext.Default.ConverseParams);
        using var doc = JsonDocument.Parse(json);
        var impression = doc.RootElement.GetProperty("impressions")[0];
        Assert.Equal((1, 0, "Sharp, but fair."), (impression.GetProperty("from").GetInt32(), impression.GetProperty("to").GetInt32(), impression.GetProperty("text").GetString()));
        Assert.Equal(2, doc.RootElement.GetProperty("knows").GetArrayLength());

        var wire = JsonSerializer.Deserialize(
            """{"lines":[{"speaker":0,"text":"Hi."}],"sides":[],"escalation":"none","knows":[{"from":0,"to":1,"learned":"Bo was a miner.","impression":null},{"from":0,"to":1,"learned":"again","impression":null},{"from":2,"to":0,"learned":"x","impression":"y"}]}""",
            RpcJsonContext.Default.ConverseWireResult)!;
        var result = ConverseWire.Result(job, wire);
        Assert.Equal([new KnowsLearned(0, 1, "Bo was a miner.", null)], result.Knows);
    }
}
