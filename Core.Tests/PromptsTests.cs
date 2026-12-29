using System.Xml.Linq;
using AICore.Profiles;

namespace AICore.Tests;

// Prompts.Lookup is process-wide, so the tests that install one run in sequence.
[Collection("Prompts")]
public class PromptsTests : IDisposable
{
    public void Dispose()
    {
        Prompts.Lookup = static _ => null;
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Without_a_lookup_every_prompt_is_english()
    {
        Assert.Equal("day 4, 14h", Prompts.Text(Prompts.Grounding.EventTime, 4, "14"));
        Assert.Equal("Current state:", Prompts.Text(Prompts.Grounding.AnchorsState));
        Assert.Equal("Type: wood\nMaterial: oak\nQuality: good", Prompts.Text(Prompts.Artworks.ArtShort, "wood", "oak", "good"));
    }

    [Fact]
    public void A_translation_is_used_when_it_takes_the_english_placeholders()
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Prompts.Grounding.EventTime.Key] = "Tag {0}, {1} Uhr",
            [Prompts.Grounding.DeathOf.Key] = "{0} starb an {2}",
            [Prompts.Grounding.AnchorsState.Key] = "Aktueller Stand:",
            [Prompts.Grounding.Labelled.Key] = "{1} <- {0} {2}",
        };
        Prompts.Lookup = key => texts.GetValueOrDefault(key);
        Assert.Equal("Tag 4, 14 Uhr", Prompts.Text(Prompts.Grounding.EventTime, 4, "14"));
        Assert.Equal("Aktueller Stand:", Prompts.Text(Prompts.Grounding.AnchorsState));
        // a translation missing a placeholder, or with one too many, reads as English
        Assert.Equal("Ana (colonist) died of flu", Prompts.Text(Prompts.Grounding.DeathOf, "Ana", "colonist", "flu"));
        Assert.Equal("Raid: text", Prompts.Text(Prompts.Grounding.Labelled, "Raid", "text"));
        // a key the language lacks reads as English
        Assert.Equal("fleeting", Prompts.Text(Prompts.Grounding.DecayFleeting));
    }

    [Fact]
    public void Numbers_are_formatted_invariantly()
    {
        Assert.Equal("salience 8", Prompts.Text(Prompts.Grounding.EventSalience, 8));
        Assert.Equal("raid by Pirates, 1200 points", Prompts.Text(Prompts.Grounding.IncidentByPoints, "raid", "Pirates", 1200));
    }

    [Fact]
    public void Lists_join_as_the_language_lists_them()
    {
        Assert.Equal("", Prompts.ListAnd([]));
        Assert.Equal("a", Prompts.ListAnd(["a"]));
        Assert.Equal("a and b", Prompts.ListAnd(["a", "b"]));
        Assert.Equal("a, b and c", Prompts.ListAnd(["a", "", "b", "c"]));
        Assert.Equal("a, b, c", Prompts.ListComma(["a", "b", "c"]));
        Assert.Equal("", Prompts.ListComma([null, ""]));
        Prompts.Lookup = key => key == Prompts.Lists.ListAnd.Key ? "{0} und {1}" : key == Prompts.Lists.ListComma.Key ? "{0}、{1}" : null;
        Assert.Equal("a、b und c", Prompts.ListAnd(["a", "b", "c"]));
    }

    [Fact]
    public void Every_key_is_unique_prefixed_and_formats_with_its_placeholders()
    {
        var keys = Prompts.All.Select(key => key.Key).ToList();
        Assert.Equal(217, keys.Count);
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, key => Assert.StartsWith("RWAI_Prompt", key, StringComparison.Ordinal));
        foreach (var key in Prompts.All)
        {
            Assert.Same(key.English, TextFrame.Checked(key.English, key.English));
            var count = Enumerable.Range(0, 12).Count(i => key.English.Contains("{" + i + "}", StringComparison.Ordinal));
            _ = Prompts.Text(key, [.. Enumerable.Repeat<object>("x", count)]);
        }
    }

    [Fact]
    public void A_frame_with_eleven_placeholders_is_checked_whole()
    {
        var english = string.Join(' ', Enumerable.Range(0, 11).Select(i => "{" + i + "}"));
        var translated = string.Join(' ', Enumerable.Range(0, 11).Reverse().Select(i => "{" + i + "}"));
        Assert.Same(translated, TextFrame.Checked(english, translated));
        Assert.Same(english, TextFrame.Checked(english, "{0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {"));
    }

    [Fact]
    public void The_english_keyed_file_carries_the_catalogue_word_for_word()
    {
        var path = FindUp(Path.Combine("Languages", "English", "Keyed", "Prompts.xml"));
        Assert.NotNull(path);
        var keyed = XDocument.Load(path).Root!.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value.Replace("\\n", "\n", StringComparison.Ordinal), StringComparer.Ordinal);
        Assert.Equal(Prompts.All.Count, keyed.Count);
        foreach (var key in Prompts.All)
            Assert.Equal(key.English, keyed[key.Key]);
    }

    [Fact]
    public void Every_translated_keyed_file_holds_only_frames_the_english_accepts()
    {
        var english = FindUp(Path.Combine("Languages", "English", "Keyed", "Prompts.xml"));
        Assert.NotNull(english);
        var byKey = Prompts.All.ToDictionary(key => key.Key, StringComparer.Ordinal);
        var languages = new DirectoryInfo(english).Parent!.Parent!.Parent!.FullName;
        var folders = Directory.GetDirectories(languages).Where(dir => !dir.EndsWith("English", StringComparison.Ordinal)).ToList();
        Assert.Equal(26, folders.Count);
        foreach (var folder in folders)
        {
            var file = Path.Combine(folder, "Keyed", "Prompts.xml");
            Assert.True(File.Exists(file), file);
            foreach (var element in XDocument.Load(file).Root!.Elements())
            {
                var translated = element.Value.Replace("\\n", "\n", StringComparison.Ordinal);
                Assert.Same(translated, TextFrame.Checked(byKey[element.Name.LocalName].English, translated));
            }
        }
    }

    [Fact]
    public void Every_translated_ui_file_holds_only_frames_the_english_accepts()
    {
        var coreEnglish = FindUp(Path.Combine("Languages", "English", "Keyed", "Translations.xml"));
        Assert.NotNull(coreEnglish);
        var coreRoot = new DirectoryInfo(coreEnglish).Parent!.Parent!.Parent!.Parent!;
        var roots = new List<string> { coreRoot.FullName };
        if (coreRoot.Parent is { } superproject)
        {
            foreach (var sibling in new[] { "AIItems", "AIConversations" })
            {
                var candidate = Path.Combine(superproject.FullName, sibling);
                if (Directory.Exists(Path.Combine(candidate, "Languages", "English", "Keyed"))) roots.Add(candidate);
            }
        }
        foreach (var modRoot in roots)
        {
            var englishFile = Path.Combine(modRoot, "Languages", "English", "Keyed", "Translations.xml");
            var byKey = XDocument.Load(englishFile).Root!.Elements()
                .ToDictionary(e => e.Name.LocalName, e => e.Value.Replace("\\n", "\n", StringComparison.Ordinal), StringComparer.Ordinal);
            var folders = Directory.GetDirectories(Path.Combine(modRoot, "Languages"))
                .Where(dir => !dir.EndsWith("English", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(26, folders.Count);
            foreach (var folder in folders)
            {
                var file = Path.Combine(folder, "Keyed", "Translations.xml");
                Assert.True(File.Exists(file), file);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in XDocument.Load(file).Root!.Elements())
                {
                    var key = element.Name.LocalName;
                    Assert.True(byKey.TryGetValue(key, out var english), $"{file}: unexpected key {key}");
                    Assert.True(seen.Add(key), $"{file}: duplicate key {key}");
                    var translated = element.Value.Replace("\\n", "\n", StringComparison.Ordinal);
                    Assert.Same(translated, TextFrame.Checked(english, translated));
                }
                Assert.Equal(byKey.Count, seen.Count);
            }
        }
    }

    private static string? FindUp(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}

[CollectionDefinition("Prompts", DisableParallelization = true)]
public class PromptsCollection;
