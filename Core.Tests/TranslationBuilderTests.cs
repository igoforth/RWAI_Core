using AICore.Jobs;
using AICore.Profiles;
using AICore.Providers;

namespace AICore.Tests;

// The translation's markers, the faults a reply can make with them and the one retry they earn, and how a reply's
// texts are read: words and phrases lowered, whole sentences kept, Chinese and Japanese punctuation made full width.
public class TranslationBuilderTests
{
    private const string Ana = "⟦pawn:7|Ana⟧";

    private static readonly IReadOnlyList<TranslationText> Texts =
    [
        new("origin", $"{Ana} grew up among the reeds, and the reeds taught her to hunt.", TranslationKind.Origin, null),
        new("temperament", "calm", TranslationKind.PersonaWord, null),
        new("wants", "a quiet workshop", TranslationKind.PersonaPhrase, null),
        new("saga.0", $"{Ana} held the gate against the raid.", TranslationKind.Saga, SupportedLanguage.English),
        new("reason.412", "she nearly lost her arm", TranslationKind.Reason, null),
    ];

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal) { ["pawn:7"] = "Anabel" };
    private static readonly Job.Translation Job = new(7, "Anabel", Texts, Names);

    private static readonly Dictionary<string, string> Good = new(StringComparer.Ordinal)
    {
        ["origin"] = "⟦1⟧ wuchs im Schilf auf.",
        ["temperament"] = "ruhig",
        ["wants"] = "eine stille Werkstatt",
        ["saga.0"] = "⟦1⟧ hielt das Tor.",
        ["reason.412"] = "sie verlor fast ihren Arm",
    };

    private static string Json(IReadOnlyDictionary<string, string> texts) => System.Text.Json.JsonSerializer.Serialize(texts, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static Dictionary<string, string> With(params (string Key, string Text)[] changes)
    {
        var copy = new Dictionary<string, string>(Good, StringComparer.Ordinal);
        foreach (var (key, text) in changes) copy[key] = text;
        return copy;
    }

    private static IReadOnlyList<TranslationText> Asked => TranslationBuilder.Asked(Job, SupportedLanguage.English);

    private static TranslationBuilder.Markers Markers() => TranslationBuilder.Markers.Of(Asked, Names);

    [Fact]
    public void A_text_already_in_the_language_is_not_asked_for()
    {
        Assert.Equal(["origin", "temperament", "wants", "reason.412"], Asked.Select(t => t.Key));
        Assert.Equal(Texts.Select(t => t.Key), TranslationBuilder.Asked(Job, SupportedLanguage.German).Select(t => t.Key));
        // with every text in the language, all are asked for rather than none
        var english = Job with { Texts = [Texts[3]] };
        Assert.Equal(["saga.0"], TranslationBuilder.Asked(english, SupportedLanguage.English).Select(t => t.Key));
    }

    [Fact]
    public void The_shape_keeps_the_caps_the_mod_stores_under()
    {
        var schema = TranslationBuilder.Shape(Texts).ToSchema();
        Assert.Contains("{1,160}", schema["properties"]!["reason.412"]!["pattern"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("{1,750}", schema["properties"]!["origin"]!["pattern"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("{3,90}", schema["properties"]!["wants"]!["pattern"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(["origin", "temperament", "wants", "saga.0", "reason.412"], ((System.Text.Json.Nodes.JsonObject)schema["properties"]!).Select(p => p.Key));
    }

    [Fact]
    public void Parsing_lowercases_words_and_phrases_and_keeps_whole_sentences()
    {
        var longOrigin = string.Concat(Enumerable.Repeat("Anabel wuchs auf. ", 30)) + "Und dann";
        var parsed = TranslationBuilder.ParseReply(Json(With(("origin", longOrigin[..Math.Min(600, longOrigin.Length)]), ("temperament", "Ruhig"), ("wants", "Eine Werkstatt"))), Asked, Names, SupportedLanguage.English);
        Assert.Equal("ruhig", parsed["temperament"]);
        Assert.Equal("eine Werkstatt", parsed["wants"]);
        Assert.EndsWith(".", parsed["origin"], StringComparison.Ordinal);
        Assert.True(parsed["origin"].Length <= 600);
        Assert.Equal("Anabel's own forge", TranslationBuilder.ParseReply(Json(With(("wants", "Anabel's own forge"))), Asked, Names, SupportedLanguage.English)["wants"]);
        // the language lowers the word: Turkish I
        Assert.Equal("ısıl", TranslationBuilder.ParseReply(Json(With(("temperament", "Isıl"))), Asked, Names, SupportedLanguage.Turkish)["temperament"]);
        _ = Assert.Throws<StructuredReplyException>(() => TranslationBuilder.ParseReply(Json(With(("temperament", "sehr ruhig"))), Asked, Names, SupportedLanguage.English));
        _ = Assert.Throws<StructuredReplyException>(() => TranslationBuilder.ParseReply(Json(With(("wants", " "))), Asked, Names, SupportedLanguage.English));
    }

    [Fact]
    public void Markers_number_each_key_once_and_write_back_the_current_name()
    {
        IReadOnlyList<TranslationText> two =
        [
            new("origin", "⟦pawn:7|Ana⟧ met ⟦pawn:8|Bo⟧, and ⟦pawn:7|Ana⟧ stayed.", TranslationKind.Origin, null),
            new("saga.0", "⟦pawn:8|Bo⟧ left.", TranslationKind.Saga, null),
        ];
        var found = TranslationBuilder.Markers.Of(two, Names);
        Assert.Equal("⟦1⟧ met ⟦2⟧, and ⟦1⟧ stayed.", found.Mark(two[0].Text));
        Assert.Equal("⟦2⟧ left.", found.Mark(two[1].Text));
        Assert.Equal([1, 2], found.Shown(two[0].Text));
        // a key the job's names lack writes back the name its placeholder stored
        Assert.Equal("Bo und Anabel, ⟦9⟧", found.Unmark("⟦2⟧ und ⟦1⟧, ⟦9⟧"));
        Assert.Equal(2, found.Count);
    }

    [Fact]
    public void A_mishandled_marker_is_found()
    {
        var faults = TranslationBuilder.MarkerFaults(With(("saga.0", "Sie hielt das Tor."), ("origin", "Sie wuchs im Schilf auf.")), Asked, Markers());
        Assert.Equal([new TranslationBuilder.MarkerFault("origin", "⟦1⟧", Prompts.Translations.TranslateLost)], faults);
        var extra = TranslationBuilder.MarkerFaults(With(("wants", "⟦1⟧s Werkstatt"), ("reason.412", "⟦2⟧ fiel")), Asked, Markers());
        Assert.Equal([("wants", "⟦1⟧", Prompts.Translations.TranslateExtra), ("reason.412", "⟦2⟧", Prompts.Translations.TranslateExtra)], extra.Select(f => (f.TextKey, f.Marker, f.Key)));
        Assert.Empty(TranslationBuilder.MarkerFaults(Good, Asked, Markers()));
    }

    [Theory]
    [InlineData("黑猩猩（⟦1⟧）在芦苇丛中长大。")]
    [InlineData("Schimpanse (⟦1⟧) wuchs auf.")]
    [InlineData("黑猩猩「⟦1⟧」长大了。")]
    public void A_name_written_out_beside_its_marker_is_a_fault(string origin)
    {
        var faults = TranslationBuilder.MarkerFaults(With(("origin", origin)), Asked, Markers());
        Assert.Equal([new TranslationBuilder.MarkerFault("origin", "⟦1⟧", Prompts.Translations.TranslateGlossed)], faults);
        Assert.Equal("[origin] writes a name beside the marker ⟦1⟧; write the marker alone", new TranslationBuilder().Fault(Json(With(("origin", origin))), Job, new BuildContext(null, null, SupportedLanguage.English)));
    }

    [Fact]
    public void Chinese_punctuation_is_made_full_width()
    {
        var parsed = TranslationBuilder.ParseReply(Json(With(("origin", "⟦1⟧说:你好,朋友! (他很累)"))), Asked, Names, SupportedLanguage.ChineseSimplified);
        Assert.Equal("⟦1⟧说：你好，朋友！（他很累）", parsed["origin"]);
        var german = TranslationBuilder.ParseReply(Json(With(("origin", "⟦1⟧ sagte: Hallo, Freund!"))), Asked, Names, SupportedLanguage.German);
        Assert.Equal("⟦1⟧ sagte: Hallo, Freund!", german["origin"]);
    }

    private static JobRunner Runner(FakeProvider provider)
    {
        var table = new Dictionary<Type, IJobBuilder>();
        JobBuilders.Register(table);
        return new JobRunner(table, () => null) { Provider = provider };
    }

    private static JobRequest Request(Job.Translation job) => new(1, DateTime.UtcNow, SupportedLanguage.English, job);

    [Fact]
    public async Task A_reply_that_lost_a_name_is_asked_for_again_then_refused()
    {
        var asked = Good.Where(kv => kv.Key != "saga.0").ToDictionary(StringComparer.Ordinal);
        var lost = new Dictionary<string, string>(asked, StringComparer.Ordinal) { ["origin"] = "Sie wuchs im Schilf auf." };
        var provider = new FakeProvider(constrains: true);
        provider.Replies.Enqueue(Json(lost));
        provider.Replies.Enqueue(Json(asked));
        var response = await Runner(provider).SendAsync(Request(Job), CancellationToken.None);
        Assert.Equal(2, provider.Prompts.Count);
        Assert.Contains("[origin] lost the marker ⟦1⟧", provider.Prompts[1], StringComparison.Ordinal);
        Assert.StartsWith(provider.Prompts[0] + "\n\n", provider.Prompts[1], StringComparison.Ordinal);
        var result = Assert.IsType<JobResult.Translation>(response.Result);
        Assert.Equal("Anabel wuchs im Schilf auf.", result.Texts["origin"]);
        // the entry already in English comes back as it was sent
        Assert.Equal(Texts[3].Text, result.Texts["saga.0"]);
        Assert.Equal(Texts.Select(t => t.Key).Order(StringComparer.Ordinal), result.Texts.Keys.Order(StringComparer.Ordinal));

        var stubborn = new FakeProvider(constrains: true);
        stubborn.Replies.Enqueue(Json(lost));
        stubborn.Replies.Enqueue(Json(lost));
        var error = await Assert.ThrowsAsync<StructuredReplyException>(() => Runner(stubborn).SendAsync(Request(Job), CancellationToken.None));
        Assert.Contains("lost the marker", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_translated_name_is_asked_for_again()
    {
        var asked = Good.Where(kv => kv.Key != "saga.0").ToDictionary(StringComparer.Ordinal);
        var provider = new FakeProvider(constrains: true);
        provider.Replies.Enqueue(Json(new Dictionary<string, string>(asked, StringComparer.Ordinal) { ["origin"] = "黑猩猩（⟦1⟧）在芦苇丛中长大。" }));
        provider.Replies.Enqueue(Json(new Dictionary<string, string>(asked, StringComparer.Ordinal) { ["origin"] = "⟦1⟧在芦苇丛中长大。" }));
        var response = await Runner(provider).SendAsync(Request(Job), CancellationToken.None);
        Assert.Contains("⟦1⟧", provider.Prompts[1].Split("\n\n")[^1], StringComparison.Ordinal);
        Assert.Equal("Anabel在芦苇丛中长大。", Assert.IsType<JobResult.Translation>(response.Result).Texts["origin"]);
    }

    [Fact]
    public async Task A_reply_out_of_shape_fails_without_a_marker_retry()
    {
        var provider = new FakeProvider(constrains: true);
        provider.Replies.Enqueue(Json(With(("temperament", "sehr ruhig"))));
        _ = await Assert.ThrowsAsync<StructuredReplyException>(() => Runner(provider).SendAsync(Request(Job), CancellationToken.None));
        Assert.Single(provider.Prompts);
    }
}
