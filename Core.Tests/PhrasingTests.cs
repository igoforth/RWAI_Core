using AICore.Conversations;
using AICore.Phrasing;
using AICore.Profiles;

namespace AICore.Tests;

public class PunctuationTests
{
    [Theory]
    [InlineData("他说:你好,朋友!", "他说：你好，朋友！")]
    [InlineData("你还好吗?", "你还好吗？")]
    [InlineData("她 ( 很累 ) 。", "她（很累）。")]
    [InlineData("黑猩猩(Black)走了;他哭了", "黑猩猩（Black）走了；他哭了")]
    [InlineData("Ana, 你好", "Ana，你好")]
    // Latin and numbers between Latin keep their marks
    [InlineData("在3:00, AI cores很贵", "在3:00, AI cores很贵")]
    [InlineData("x (y) z", "x (y) z")]
    public void Marks_next_to_chinese_are_made_full_width(string text, string expected) =>
        Assert.Equal(expected, Punctuation.FullWidth(text, SupportedLanguage.ChineseSimplified));

    [Fact]
    public void Japanese_takes_its_own_comma_and_other_languages_are_left_alone()
    {
        Assert.Equal("彼は言った：こんにちは、友よ", Punctuation.FullWidth("彼は言った:こんにちは,友よ", SupportedLanguage.Japanese));
        Assert.Equal("그는 말했다: 안녕, 친구", Punctuation.FullWidth("그는 말했다: 안녕, 친구", SupportedLanguage.Korean));
        Assert.Equal("Er sagte: Hallo, Freund!", Punctuation.FullWidth("Er sagte: Hallo, Freund!", SupportedLanguage.German));
    }
}

public class WholeSentencesTests
{
    [Fact]
    public void A_text_cut_by_a_cap_keeps_whole_sentences()
    {
        var first = string.Concat(Enumerable.Repeat("Ana remembers the raid. ", 10));
        Assert.Equal(first.Trim(), WholeSentences.Keep(first + "She also remembers the long walk back to the"));
        Assert.Equal("Ana sleeps.", WholeSentences.Keep("Ana sleeps."));
        Assert.Equal("Ana sleeps", WholeSentences.Keep("Ana sleeps"));
        Assert.Equal("Ana. " + new string('x', 200), WholeSentences.Keep("Ana. " + new string('x', 200)));
        Assert.Equal("", WholeSentences.Keep(""));
    }
}

public class PhraseCaseTests
{
    private const string Origin = "Ana grew up on a farm world. She became a hunter under Old Tamsin.";

    [Theory]
    [InlineData("A herd of loyal beasts", "a herd of loyal beasts")]
    [InlineData("Being forgotten", "being forgotten")]
    [InlineData("the sea", "the sea")]
    [InlineData("Ana's old bow", "Ana's old bow")]
    [InlineData("Tamsin's approval", "Tamsin's approval")]
    [InlineData("Morg returning", "Morg returning")]
    [InlineData("AI cores humming", "AI cores humming")]
    [InlineData("She hums", "she hums")]
    [InlineData("3 meals a day", "3 meals a day")]
    [InlineData("Ödets nycker", "ödets nycker")]
    public void A_phrase_opens_lowercase_unless_it_opens_with_a_name(string phrase, string expected)
    {
        var names = PhraseCase.KnownNames("Ana Reed", Origin + " Years later Morg's sling found her.");
        Assert.Equal(expected, PhraseCase.Phrase(phrase, names));
    }

    [Theory]
    [InlineData(SupportedLanguage.English, "A quiet kitchen at night.", "a quiet kitchen at night")]
    [InlineData(SupportedLanguage.English, "Ana's old rifle.", "Ana's old rifle")]
    [InlineData(SupportedLanguage.English, "waiting for the thaw...", "waiting for the thaw...")]
    [InlineData(SupportedLanguage.German, "Eine ruhige Küche.", "Eine ruhige Küche")]
    [InlineData(SupportedLanguage.German, "nachts Brot backen", "nachts Brot backen")]
    [InlineData(SupportedLanguage.Turkish, "Issız bir ev.", "ıssız bir ev")]
    [InlineData(SupportedLanguage.Turkish, "İyi bir tüfek", "iyi bir tüfek")]
    [InlineData(SupportedLanguage.Japanese, "静かな台所。", "静かな台所")]
    [InlineData(SupportedLanguage.French, "Ébranler les certitudes.", "ébranler les certitudes")]
    public void A_phrase_is_cased_and_closed_as_its_language_writes_a_character_sheet(SupportedLanguage language, string phrase, string expected) =>
        Assert.Equal(expected, PhraseCase.Phrase(phrase, PhraseCase.KnownNames("Ana Reed", Origin), language));

    [Fact]
    public void Words_lower_as_the_language_does()
    {
        Assert.Equal("ısıl", PhraseCase.Lower("Isıl", SupportedLanguage.Turkish));
        Assert.Equal("ince", PhraseCase.Lower("İnce", SupportedLanguage.Turkish));
        Assert.Equal("intikam için yaptı", PhraseCase.Phrase("İntikam için yaptı.", new HashSet<string>(StringComparer.Ordinal), SupportedLanguage.Turkish));
        Assert.Equal("isil", PhraseCase.Lower("Isil"));
        Assert.Equal("静か", PhraseCase.Lower("静か", SupportedLanguage.Japanese));
    }

    [Fact]
    public void The_known_names_are_the_pawn_and_the_origin_s_capitalised_words()
    {
        var names = PhraseCase.KnownNames("Ana Reed", "Ana grew up under Old Tamsin. Then Morg's raiders came.");
        Assert.Equal(["Ana", "Morg", "Old", "Reed", "Tamsin"], names.Order(StringComparer.Ordinal));
    }
}

public class GistTests
{
    [Theory]
    // a gist under its cap stays as said, a dangling mark aside
    [InlineData("Grandfather and grandson trade complaints about heat, work,", "Grandfather and grandson trade complaints about heat, work")]
    // one the cap stopped drops its cut clause, else its cut word
    [InlineData("Lester falls; Watkins and Arielle flee, torn between survival and going back for him at once", "Lester falls; Watkins and Arielle flee")]
    [InlineData("Lester falls and Watkins and Arielle flee the raiders together while the husky holds the gate open for", "Lester falls and Watkins and Arielle flee the raiders together while the husky holds the")]
    [InlineData("  the   pig\tat supper ", "the pig at supper")]
    public void A_gist_that_reached_its_cap_ends_whole(string gist, string kept) => Assert.Equal(kept, Gist.Fit(gist[..Math.Min(gist.Length, Gist.Max)]));

    [Fact]
    public void A_script_without_spaces_keeps_the_characters_that_fit()
    {
        var long60 = string.Concat(Enumerable.Repeat("祖父", 60));
        Assert.Equal(string.Concat(Enumerable.Repeat("祖父", 45)), Gist.Fit(long60[..Gist.Max]));
        Assert.True(Gist.Target < Gist.Max);
    }
}

public class StatedLengthTests
{
    [Fact]
    public void A_budget_is_stated_in_the_language_s_own_characters()
    {
        Assert.Equal(420, SituationText.Stated(420, SupportedLanguage.English));
        Assert.Equal(168, SituationText.Stated(420, SupportedLanguage.ChineseSimplified));
        Assert.Equal(144, SituationText.Stated(360, SupportedLanguage.Japanese));
        Assert.Equal(120, SituationText.Stated(300, SupportedLanguage.Korean));
        Assert.Equal(300, SituationText.Stated(300, SupportedLanguage.Russian));
    }
}
