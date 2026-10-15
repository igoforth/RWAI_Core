using System.Globalization;
using System.Text;
using AICore.Diagnostics;

namespace AICore.Tests.Diagnostics;

public class TraceFormatTests
{
    private sealed record Payload(string Name, int Count);

    private sealed class Plain;

    private sealed class Throws
    {
        public override string ToString() => throw new InvalidOperationException("no");
    }

    private sealed class Nested
    {
        public override string ToString() => TraceFormat.Value(this);
    }

    [Fact]
    public void Primitives_are_invariant()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal("1234.5", TraceFormat.Value(1234.5));
            Assert.Equal("-7", TraceFormat.Value(-7L));
            Assert.Equal("00:00:01.5000000", TraceFormat.Value(TimeSpan.FromSeconds(1.5)));
            Assert.Equal("ff", TraceFormat.Value(255, "x"));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void A_message_string_keeps_two_thousand_characters_and_a_nested_one_two_hundred()
    {
        var text = new string('a', 2500);

        Assert.Equal(new string('a', 2000) + "…(+500)", TraceFormat.Value(text));
        Assert.Equal(new string('a', 250), TraceFormat.Value(new string('a', 250)));
        Assert.Equal("[\"" + new string('a', 200) + "\"…(+50)]", TraceFormat.Value(new[] { new string('a', 250) }));
        Assert.Equal(new string('a', 200) + "…(+50)", TraceFormat.Value(new Wordy(new string('a', 250))));
    }

    private sealed record Wordy(string Text)
    {
        public override string ToString() => Text;
    }

    [Fact]
    public void A_collection_shows_its_first_items_and_the_count()
    {
        Assert.Equal("[1, 2, 3]", TraceFormat.Value(new[] { 1, 2, 3 }));
        Assert.Equal("[0, 1, 2, 3, 4, 5, 6, 7, …(+12)]", TraceFormat.Value(Enumerable.Range(0, 20).ToList()));
        Assert.Equal("[\"a\", \"b\\nc\"]", TraceFormat.Value(new List<string> { "a", "b\nc" }));
        Assert.Equal("[]", TraceFormat.Value(Array.Empty<int>()));
    }

    [Fact]
    public void Nesting_stops_at_the_depth_limit()
    {
        var deep = new List<object> { new List<object> { new List<int> { 1, 2 } } };

        Assert.Equal("[[List`1[2]]]", TraceFormat.Value(deep));
    }

    [Fact]
    public void A_lazy_enumerable_is_never_walked()
    {
        var walked = 0;
        IEnumerable<int> Lazy()
        {
            walked++;
            yield return 1;
        }

        var value = TraceFormat.Value(Lazy());

        Assert.Equal(0, walked);
        Assert.Contains("Lazy", value, StringComparison.Ordinal);
        Assert.Matches("#[0-9a-f]+$", value);
    }

    [Fact]
    public void A_record_prints_its_members_and_a_plain_type_its_name_and_hash()
    {
        var plain = new Plain();

        Assert.Equal("Payload { Name = art, Count = 2 }", TraceFormat.Value(new Payload("art", 2)));
        Assert.Equal($"Plain#{plain.GetHashCode():x}", TraceFormat.Value(plain));
        Assert.Equal("null", TraceFormat.Value<Plain?>(null));
    }

    [Fact]
    public void A_failing_formatter_reports_instead_of_throwing()
    {
        Assert.Equal("<format error: InvalidOperationException>", TraceFormat.Value(new Throws()));
        Assert.Equal("[<format error: InvalidOperationException>]", TraceFormat.Value(new object[] { new Throws() }));
    }

    [Fact]
    public void A_formatter_that_formats_itself_bottoms_out()
    {
        var value = TraceFormat.Value(new Nested());

        Assert.StartsWith("Nested#", value, StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_and_query_strings_stay_out()
    {
        Assert.Equal("«redacted:7 chars»", TraceFormat.Secret("hunter2"));
        Assert.Equal("null", TraceFormat.Secret(null));
        Assert.Equal("https://example.com/path", TraceFormat.Value(new Uri("https://example.com/path?token=abc")));
        Assert.True(TraceFormat.IsSecretKey("Authorization"));
        Assert.True(TraceFormat.IsSecretKey("api_key"));
        Assert.False(TraceFormat.IsSecretKey("job"));
    }

    [Fact]
    public void An_exception_shows_its_type_message_first_frames_and_inner()
    {
        Exception caught;
        try
        {
            try
            {
                throw new InvalidOperationException("inner");
            }
            catch (InvalidOperationException inner)
            {
                throw new IOException("outer", inner);
            }
        }
        catch (IOException ex)
        {
            caught = ex;
        }

        var text = TraceFormat.Describe(caught);
        var lines = text.Split('\n');

        Assert.Equal("IOException: outer", lines[0]);
        Assert.StartsWith("   at ", lines[1], StringComparison.Ordinal);
        Assert.Contains("<- InvalidOperationException: inner", lines, StringComparer.Ordinal);
        Assert.Equal(text, TraceFormat.Value(caught));
        Assert.True(lines.Count(l => l.StartsWith("   at ", StringComparison.Ordinal)) <= 2 * TraceFormat.MaxFrames);
    }

    [Fact]
    public void Append_writes_into_a_caller_builder()
    {
        var builder = new StringBuilder("job ");
        TraceFormat.Append(builder, 12);
        TraceFormat.Append(builder, " ");
        TraceFormat.Append(builder, (string?)null);

        Assert.Equal("job 12 null", builder.ToString());
    }
}
