using System.Text.Json;
using GNative.Core.Search;
using Xunit;

namespace GNative.Core.Tests.Search;

/// <summary>Ported from the Swift <c>SerializerTests</c> (GNSearchTests).</summary>
public class SerializerTests
{
    private static string Canon(string input) => QueryParser.Parse(input).GmailString;

    public static TheoryData<string> RoundTrips =>
        [
            "meeting", "meeting notes", "\"hello world\"", "from:ana@example.test", "to:bob cc:carol bcc:dave", "subject:hello",
            "label:work", "in:inbox", "is:unread", "has:attachment", "filename:pdf", "category:social", "after:2024/03/05",
            "before:2024/12/31", "after:1709600000", "older_than:1y", "newer_than:7d", "larger:10M", "smaller:500K", "larger:1000000",
            "list:news.example.test", "-spam", "-from:bob", "a OR b", "a OR b OR c", "from:a OR from:b", "label:\"My Label\"",
            "from:\"Ana Beltr\u00E3o\"", "a\u00E7\u00E3o reuni\u00E3o", "+unicorn", "e-mail", "http://example.test",
        ];

    [Theory]
    [MemberData(nameof(RoundTrips))]
    public void SimpleTermsRoundTripUnchanged(string input) => Assert.Equal(input, Canon(input));

    [Fact]
    public void BracesBecomeOr()
    {
        Assert.Equal("from:a OR from:b", Canon("{from:a from:b}"));
        Assert.Equal("x (a OR b OR c)", Canon("x {a b c}"));
    }

    [Fact]
    public void GroupedOperatorsAreDistributed()
    {
        Assert.Equal("subject:dinner subject:movie", Canon("subject:(dinner movie)"));
        Assert.Equal("from:a OR from:b", Canon("from:(a OR b)"));
    }

    [Fact]
    public void OrInsideAndIsParenthesized()
    {
        Assert.Equal("a (b OR c) d", Canon("a b OR c d"));
        Assert.Equal("x (a OR b)", Canon("x (a OR b)"));
    }

    [Fact]
    public void AndInsideOrIsParenthesized()
    {
        Assert.Equal("(a b) OR c", Canon("(a b) OR c"));
        Assert.Equal("(a b) OR c", Canon("{(a b) c}"));
    }

    [Fact]
    public void NegatedGroups()
    {
        Assert.Equal("-(a b)", Canon("-(a b)"));
        Assert.Equal("-(a OR b)", Canon("-(a OR b)"));
        Assert.Equal("-(a OR b)", Canon("-{a b}"));
        Assert.Equal("a OR -b", Canon("a OR -b"));
    }

    [Fact]
    public void OperatorNamesAreLowercased() => Assert.Equal("from:Ana is:unread", Canon("FROM:Ana IS:UNREAD"));

    [Fact]
    public void CurlyQuotesAreWrittenStraight() => Assert.Equal("\"hello world\"", Canon("\u201Chello world\u201D"));

    [Fact]
    public void DateFormatsAreNormalized()
    {
        Assert.Equal("after:2024/03/05", Canon("after:2024-3-5"));
        Assert.Equal("after:2024/03/05", Canon("after:03/05/2024"));
    }

    [Fact]
    public void UnitsAreNormalized()
    {
        Assert.Equal("larger:10M", Canon("larger:10m"));
        Assert.Equal("older_than:2y", Canon("older_than:2Y"));
    }

    [Fact]
    public void InvalidValuesAreSentAsTyped()
    {
        Assert.Equal("after:yesterday", Canon("after:yesterday"));
        Assert.Equal("larger:big", Canon("larger:big"));
    }

    [Fact]
    public void WordsThatWouldBeMisreadAreQuoted()
    {
        Assert.Equal("\"OR\"", QueryTerm.Word("OR").GmailString);
        Assert.Equal("\"-x\"", QueryTerm.Word("-x").GmailString);
        Assert.Equal("\"from:bob\"", QueryTerm.Word("from:bob").GmailString);
        Assert.Equal("\"two words\"", QueryTerm.Word("two words").GmailString);
        Assert.Equal("\"(x)\"", QueryTerm.Word("(x)").GmailString);
    }

    [Fact]
    public void QuotesInsideTextAreDropped() =>
        Assert.Equal("\"say hi now\"", QueryTerm.Phrase("say \"hi\" now").GmailString);

    [Fact]
    public void SerializingTwiceIsStable()
    {
        string[] inputs =
        [
            "a b OR c d", "{a b} -c", "subject:(x y) from:{a b}", "-(a OR b) c", "((a))", "(a OR (b c)) d", "a OR (b OR c)",
            "-\"a b\" \"c\"", "from:a OR (to:b cc:c)", "--a", "-OR",
        ];
        foreach (var input in inputs)
        {
            Assert.Equal(Canon(input), Canon(Canon(input)));
        }
    }

    [Fact]
    public void ParseSerializeParseKeepsTheTree()
    {
        string[] inputs =
        [
            "a b OR c d", "{a b} -c", "subject:(x y) from:{a b}", "-(a OR b) c", "(a OR (b c)) d", "from:a OR (to:b cc:c)",
            "label:\"My Label\" after:2024/01/01 -has:attachment", "\"exact phrase\" -\"other phrase\"",
            "larger:5M newer_than:3d is:unread in:inbox category:updates",
        ];
        foreach (var input in inputs)
        {
            var first = QueryParser.Parse(input);
            Assert.True(QueryParser.Parse(first.GmailString) == first, input);
        }
    }

    [Fact]
    public void CanonicalFormOfGroupedQuery() =>
        Assert.Equal("(from:a OR from:b) subject:x", QueryParser.Parse("{from:a from:b} subject:x").GmailString);

    /// <summary>Property test: the parser never fails and the Gmail string is a fixed point.</summary>
    [Fact]
    public void RandomInputsNeverFailAndStringIsAFixedPoint()
    {
        var generator = new Lcg(0xC0FF_EE00_1234_5678);
        for (var count = 0; count < 5000; count++)
        {
            var input = generator.Input();
            var once = QueryParser.Parse(input).GmailString;
            var second = QueryParser.Parse(once);
            Assert.True(second.GmailString == once, "input: " + input);
            Assert.True(QueryParser.Parse(second.GmailString) == second, "input: " + input);
        }
    }

    [Fact]
    public void DiagnosticsDoNotChangeTheResult()
    {
        var generator = new Lcg(0xABCD_EF01_2345_6789);
        for (var count = 0; count < 1000; count++)
        {
            var input = generator.Input();
            Assert.True(QueryParser.ParseWithDiagnostics(input).Query == QueryParser.Parse(input), "input: " + input);
        }
    }

    /// <summary>The cases shared with the Swift engine (<c>shared/vectors/search-gmail-string.json</c>); skipped where the repository root is absent.</summary>
    [Fact]
    public void SharedVectorsAgree()
    {
        var path = FindVectors("search-gmail-string.json");
        if (path is null)
        {
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var cases = document.RootElement.GetProperty("cases");
        Assert.True(cases.GetArrayLength() > 0);
        foreach (var item in cases.EnumerateArray())
        {
            Assert.Equal(item.GetProperty("gmail").GetString(), Canon(item.GetProperty("input").GetString()!));
        }
    }

    internal static string? FindVectors(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "shared", "vectors", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Deterministic generator (Knuth LCG), as in the Swift property tests.</summary>
    private sealed class Lcg(ulong seed)
    {
        private static readonly string[] Fragments =
        [
            "a", "b", "meeting", "a\u00E7\u00E3o", "\u65E5\u672C", "e-mail", "+exact", "-", "--x", "-a", "-(", "(", ")", "{", "}", "\"", "\"x y\"",
            "\u201Cq r\u201D", "OR", "AND", "or", ":", "from:", "from:ana", "to:\"b c\"", "cc:(x y)", "bcc:{p q}", "subject:",
            "subject:(a -b)", "label:\"My Label\"", "in:inbox", "in:", "is:unread", "is:weird", "has:attachment", "filename:pdf",
            "category:social", "before:2024/03/05", "after:03/05/2024", "after:1709600000", "after:soon", "older_than:7d",
            "newer_than:2y", "newer_than:x", "larger:10M", "smaller:5k", "larger:big", "list:a.b", "rfc822msgid:x@y", "http://x.y",
            "10:30", "from:me", "OR-b", "-OR", "x(y)", "{a b} c", "(a OR b) c", "-{a b}", "from:(a OR b)", "\U0001F642",
        ];

        private ulong _state = seed;

        private ulong Next()
        {
            unchecked
            {
                _state = (_state * 6_364_136_223_846_793_005UL) + 1_442_695_040_888_963_407UL;
            }

            return _state >> 33;
        }

        public string Input()
        {
            var count = 1 + (int)(Next() % 8);
            var output = new System.Text.StringBuilder();
            for (var index = 0; index < count; index++)
            {
                if (index > 0 && Next() % 5 != 0)
                {
                    output.Append(' ');
                }

                output.Append(Fragments[(int)(Next() % (ulong)Fragments.Length)]);
            }

            return output.ToString();
        }
    }
}
