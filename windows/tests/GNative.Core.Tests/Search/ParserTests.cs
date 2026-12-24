using GNative.Core.Search;
using Xunit;

namespace GNative.Core.Tests.Search;

internal static class Q
{
    public static QueryExpr Word(string text) => QueryExpr.OfTerm(QueryTerm.Word(text));

    public static QueryExpr Phrase(string text) => QueryExpr.OfTerm(QueryTerm.Phrase(text));

    public static QueryExpr From(string value) => QueryExpr.OfTerm(QueryTerm.Address(AddressField.From, value));

    public static QueryExpr Subject(string value) => QueryExpr.OfTerm(QueryTerm.Subject(value));

    public static QueryExpr Raw(string name, string value) => QueryExpr.OfTerm(QueryTerm.Other(name, value));

    public static QueryExpr Term(QueryTerm term) => QueryExpr.OfTerm(term);

    public static QueryExpr Expr(string input) => QueryParser.Parse(input).Expression;

    public static QueryExpr And(params QueryExpr[] items) => QueryExpr.AndOf(items);

    public static QueryExpr Or(params QueryExpr[] items) => QueryExpr.OrOf(items);

    public static QueryExpr Not(QueryExpr inner) => QueryExpr.NotOf(inner);
}

/// <summary>Ported from the Swift <c>ParserTests</c> (GNSearchTests).</summary>
public class ParserTests
{
    [Fact]
    public void EmptyAndBlankInputIsTheEmptyQuery()
    {
        Assert.True(QueryParser.Parse(string.Empty).IsEmpty);
        Assert.True(QueryParser.Parse("   \t ").IsEmpty);
    }

    [Fact]
    public void BareWordsAreAnded() => Assert.Equal(Q.And(Q.Word("meeting"), Q.Word("notes")), Q.Expr("meeting notes"));

    [Fact]
    public void QuotedPhrase()
    {
        Assert.Equal(Q.Phrase("hello world"), Q.Expr("\"hello world\""));
        Assert.Equal(Q.And(Q.Word("a"), Q.Phrase("b c"), Q.Word("d")), Q.Expr("a \"b c\" d"));
    }

    [Fact]
    public void CurlyQuotesWorkLikeStraightQuotes()
    {
        Assert.Equal(Q.Phrase("hello world"), Q.Expr("\u201Chello world\u201D"));
        Assert.Equal(Q.Subject("a b"), Q.Expr("subject:\u201Ca b\u201D"));
    }

    [Fact]
    public void AddressOperators()
    {
        Assert.Equal(Q.From("ana@example.test"), Q.Expr("from:ana@example.test"));
        Assert.Equal(
            Q.And(
                Q.Term(QueryTerm.Address(AddressField.To, "a")),
                Q.Term(QueryTerm.Address(AddressField.Cc, "b")),
                Q.Term(QueryTerm.Address(AddressField.Bcc, "c"))),
            Q.Expr("to:a cc:b bcc:c"));
    }

    [Fact]
    public void OperatorNamesIgnoreCaseButValuesKeepIt()
    {
        Assert.Equal(Q.From("Ana"), Q.Expr("FROM:Ana"));
        Assert.Equal(Q.Term(QueryTerm.IsFlag(Flag.Unread)), Q.Expr("Is:UNREAD"));
    }

    [Fact]
    public void SubjectLabelInIsHasFilenameCategory()
    {
        Assert.Equal(Q.Subject("hello"), Q.Expr("subject:hello"));
        Assert.Equal(Q.Term(QueryTerm.Label("work")), Q.Expr("label:work"));
        Assert.Equal(Q.Term(QueryTerm.InFolder(Folder.Inbox)), Q.Expr("in:inbox"));
        Assert.Equal(Q.Term(QueryTerm.IsFlag(Flag.Of(FlagKind.Starred))), Q.Expr("is:starred"));
        Assert.Equal(Q.Term(QueryTerm.Has(HasKind.Attachment)), Q.Expr("has:attachment"));
        Assert.Equal(Q.Term(QueryTerm.Filename("pdf")), Q.Expr("filename:pdf"));
        Assert.Equal(Q.Term(QueryTerm.InCategory(Category.Promotions)), Q.Expr("category:promotions"));
    }

    [Fact]
    public void UnknownValuesOfTypedOperatorsAreKept()
    {
        Assert.Equal(Q.Term(QueryTerm.InFolder(Folder.Other("my-label"))), Q.Expr("in:my-label"));
        Assert.Equal(Q.Term(QueryTerm.IsFlag(Flag.Other("weird"))), Q.Expr("is:weird"));
        Assert.Equal("Meu-Rotulo", Category.Parse("Meu-Rotulo").Text);
        Assert.True(HasKind.Attachment.IsKnown && !HasKind.Other("x").IsKnown);
    }

    [Fact]
    public void QuotedOperatorValues()
    {
        Assert.Equal(Q.Term(QueryTerm.Label("My Label")), Q.Expr("label:\"My Label\""));
        Assert.Equal(Q.From("Ana Beltr\u00E3o"), Q.Expr("from:\"Ana Beltr\u00E3o\""));
        Assert.Equal(Q.Term(QueryTerm.Filename("report final.pdf")), Q.Expr("filename:\"report final.pdf\""));
    }

    [Fact]
    public void DateOperators()
    {
        Assert.Equal(Q.Term(QueryTerm.OnDate(DateOp.After, DateValue.Ymd(2024, 3, 5))), Q.Expr("after:2024/03/05"));
        Assert.Equal(Q.Term(QueryTerm.OnDate(DateOp.Before, DateValue.Ymd(2024, 12, 31))), Q.Expr("before:2024-12-31"));
        Assert.Equal(Q.Term(QueryTerm.OnDate(DateOp.After, DateValue.Ymd(2024, 3, 5))), Q.Expr("after:03/05/2024"));
        Assert.Equal(Q.Term(QueryTerm.OnDate(DateOp.Before, DateValue.Epoch(1_709_600_000))), Q.Expr("before:1709600000"));
    }

    [Fact]
    public void InvalidDatesArePreservedAsRawOperators()
    {
        var result = QueryParser.ParseWithDiagnostics("after:yesterday before:2024/13/40");
        Assert.Equal(Q.And(Q.Raw("after", "yesterday"), Q.Raw("before", "2024/13/40")), result.Query.Expression);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal(ParseDiagnostic.DiagnosticKind.InvalidOperatorValue("after", "yesterday"), result.Diagnostics[0].Kind);
    }

    [Fact]
    public void RelativeDates()
    {
        Assert.Equal(Q.Term(QueryTerm.Relative(RelativeOp.NewerThan, 7, TimeUnit.Day)), Q.Expr("newer_than:7d"));
        Assert.Equal(Q.Term(QueryTerm.Relative(RelativeOp.OlderThan, 1, TimeUnit.Year)), Q.Expr("older_than:1Y"));
        Assert.Equal(Q.Term(QueryTerm.Relative(RelativeOp.OlderThan, 2, TimeUnit.Month)), Q.Expr("older_than:2m"));
    }

    [Fact]
    public void Sizes()
    {
        Assert.Equal(Q.Term(QueryTerm.OfSize(SizeOp.Larger, new Size(10, SizeUnit.Megabytes))), Q.Expr("larger:10M"));
        Assert.Equal(Q.Term(QueryTerm.OfSize(SizeOp.Smaller, new Size(500, SizeUnit.Kilobytes))), Q.Expr("smaller:500k"));
        Assert.Equal(Q.Term(QueryTerm.OfSize(SizeOp.Larger, new Size(1_000_000, SizeUnit.Bytes))), Q.Expr("larger:1000000"));
    }

    [Fact]
    public void SizeBytesUse1024UnitsAndSaturate()
    {
        Assert.Equal(10UL * 1024 * 1024, new Size(10, SizeUnit.Megabytes).Bytes);
        Assert.Equal(ulong.MaxValue, new Size(ulong.MaxValue, SizeUnit.Gigabytes).Bytes);
    }

    [Fact]
    public void BadRelativeAndSizeValuesArePreserved()
    {
        Assert.Equal(Q.Raw("newer_than", "soon"), Q.Expr("newer_than:soon"));
        Assert.Equal(Q.Raw("larger", "big"), Q.Expr("larger:big"));
    }

    [Fact]
    public void KnownButUnmodeledOperatorsArePreserved()
    {
        Assert.Equal(Q.Raw("list", "news.example.test"), Q.Expr("list:news.example.test"));
        Assert.Equal(Q.Raw("rfc822msgid", "abc@example.test"), Q.Expr("rfc822msgid:abc@example.test"));
    }

    [Fact]
    public void UnknownOperatorsArePlainWords()
    {
        Assert.Equal(Q.Word("http://example.test"), Q.Expr("http://example.test"));
        Assert.Equal(Q.Word("foo:bar"), Q.Expr("foo:bar"));
        Assert.Equal(Q.Word("10:30"), Q.Expr("10:30"));
    }

    [Fact]
    public void NegationPrefix()
    {
        Assert.Equal(Q.Not(Q.Word("spam")), Q.Expr("-spam"));
        Assert.Equal(Q.Not(Q.From("bob")), Q.Expr("-from:bob"));
        Assert.Equal(Q.Not(Q.Phrase("a b")), Q.Expr("-\"a b\""));
        Assert.Equal(Q.And(Q.Word("a"), Q.Not(Q.Word("b"))), Q.Expr("a -b"));
    }

    [Fact]
    public void HyphenInsideAWordIsNotANegation()
    {
        Assert.Equal(Q.Word("e-mail"), Q.Expr("e-mail"));
        Assert.Equal(Q.Word("well-known"), Q.Expr("well-known"));
    }

    [Fact]
    public void LoneHyphenIsIgnored()
    {
        Assert.Equal(Q.And(Q.Word("a"), Q.Word("b")), Q.Expr("a - b"));
        Assert.Equal(Q.Word("a"), Q.Expr("a -"));
    }

    [Fact]
    public void OrKeywordBindsTighterThanImplicitAnd()
    {
        Assert.Equal(Q.And(Q.Word("a"), Q.Or(Q.Word("b"), Q.Word("c")), Q.Word("d")), Q.Expr("a b OR c d"));
        Assert.Equal(Q.And(Q.Or(Q.From("a"), Q.From("b")), Q.Subject("x")), Q.Expr("from:a OR from:b subject:x"));
    }

    [Fact]
    public void ChainedOr() => Assert.Equal(Q.Or(Q.Word("a"), Q.Word("b"), Q.Word("c")), Q.Expr("a OR b OR c"));

    [Fact]
    public void LowercaseOrAndAndAreWords() =>
        Assert.Equal(Q.And(Q.Word("a"), Q.Word("or"), Q.Word("b")), Q.Expr("a or b"));

    [Fact]
    public void ExplicitAndIsTheSameAsJuxtaposition()
    {
        Assert.Equal(Q.And(Q.Word("a"), Q.Word("b")), Q.Expr("a AND b"));
        Assert.Equal(Q.And(Q.Or(Q.Word("a"), Q.Word("b")), Q.Word("c")), Q.Expr("a OR b AND c"));
    }

    [Fact]
    public void NegationInsideOr() => Assert.Equal(Q.Or(Q.Word("a"), Q.Not(Q.Word("b"))), Q.Expr("a OR -b"));

    [Fact]
    public void ParenthesesGroup()
    {
        Assert.Equal(Q.Or(Q.And(Q.Word("a"), Q.Word("b")), Q.Word("c")), Q.Expr("(a b) OR c"));
        Assert.Equal(Q.And(Q.Word("x"), Q.Or(Q.Word("a"), Q.Word("b"))), Q.Expr("x (a OR b)"));
        Assert.Equal(Q.Not(Q.And(Q.Word("a"), Q.Word("b"))), Q.Expr("-(a b)"));
    }

    [Fact]
    public void BracesAreAnOrGroup()
    {
        Assert.Equal(Q.Or(Q.From("a"), Q.From("b")), Q.Expr("{from:a from:b}"));
        Assert.Equal(Q.And(Q.Word("x"), Q.Or(Q.Word("a"), Q.Word("b"), Q.Word("c"))), Q.Expr("x {a b c}"));
        Assert.Equal(Q.Or(Q.And(Q.Word("a"), Q.Word("b")), Q.Word("c")), Q.Expr("{(a b) c}"));
    }

    [Fact]
    public void OperatorsDistributeOverGroups()
    {
        Assert.Equal(Q.And(Q.Subject("dinner"), Q.Subject("movie")), Q.Expr("subject:(dinner movie)"));
        Assert.Equal(Q.Or(Q.From("a"), Q.From("b")), Q.Expr("from:(a OR b)"));
        Assert.Equal(Q.Or(Q.From("a"), Q.From("b")), Q.Expr("from:{a b}"));
        Assert.Equal(Q.And(Q.Not(Q.Subject("a")), Q.Subject("b")), Q.Expr("subject:(-a b)"));
        Assert.Equal(Q.And(Q.Subject("a b"), Q.Subject("c")), Q.Expr("subject:(\"a b\" c)"));
    }

    [Fact]
    public void NestedOperatorInsideADistributedGroupIsUntouched() =>
        Assert.Equal(Q.And(Q.Subject("a"), Q.From("b")), Q.Expr("subject:(a from:b)"));

    [Fact]
    public void WordsMayTouchParentheses() => Assert.Equal(Q.Or(Q.Word("a"), Q.Word("b")), Q.Expr("(a)OR(b)"));

    [Fact]
    public void RecoversFromUnbalancedInput()
    {
        var result = QueryParser.ParseWithDiagnostics("a) b");
        Assert.Equal(Q.And(Q.Word("a"), Q.Word("b")), result.Query.Expression);
        Assert.Equal(ParseDiagnostic.DiagnosticKind.StrayClose(")"), result.Diagnostics[0].Kind);

        result = QueryParser.ParseWithDiagnostics("(a b");
        Assert.Equal(Q.And(Q.Word("a"), Q.Word("b")), result.Query.Expression);
        Assert.Equal(ParseDiagnostic.DiagnosticKind.UnclosedGroup(")"), result.Diagnostics[0].Kind);

        result = QueryParser.ParseWithDiagnostics("{a b");
        Assert.Equal(Q.Or(Q.Word("a"), Q.Word("b")), result.Query.Expression);
        Assert.Equal(ParseDiagnostic.DiagnosticKind.UnclosedGroup("}"), result.Diagnostics[0].Kind);
    }

    [Fact]
    public void UnterminatedQuoteRunsToTheEnd()
    {
        var result = QueryParser.ParseWithDiagnostics("a \"b c");
        Assert.Equal(Q.And(Q.Word("a"), Q.Phrase("b c")), result.Query.Expression);
        Assert.Equal(ParseDiagnostic.DiagnosticKind.UnterminatedQuote, result.Diagnostics[0].Kind);
        Assert.Equal(2, result.Diagnostics[0].Offset);
    }

    [Fact]
    public void EmptyOperatorValueIsDropped()
    {
        var result = QueryParser.ParseWithDiagnostics("from: hello");
        Assert.Equal(Q.Word("hello"), result.Query.Expression);
        Assert.Equal(ParseDiagnostic.DiagnosticKind.EmptyOperatorValue("from"), result.Diagnostics[0].Kind);
        Assert.True(QueryParser.Parse("from:").IsEmpty);
    }

    [Fact]
    public void DanglingOrIsDropped()
    {
        var result = QueryParser.ParseWithDiagnostics("OR a OR");
        Assert.Equal(Q.Word("a"), result.Query.Expression);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(ParseDiagnostic.DiagnosticKind.DanglingOr, diagnostic.Kind));
    }

    [Fact]
    public void EmptyGroupsAndPhrasesVanish()
    {
        foreach (var input in new[] { "()", "{}", "\"\"", "\"   \"" })
        {
            Assert.True(QueryParser.Parse(input).IsEmpty, input);
        }

        Assert.Equal(Q.And(Q.Word("a"), Q.Word("b")), Q.Expr("a () b"));
    }

    [Fact]
    public void PlusPrefixStaysInTheWord() => Assert.Equal(Q.Word("+unicorn"), Q.Expr("+unicorn"));

    [Fact]
    public void UnicodeWordsAndValues()
    {
        Assert.Equal(Q.Word("a\u00E7\u00E3o"), Q.Expr("a\u00E7\u00E3o"));
        Assert.Equal(Q.Subject("reuni\u00E3o"), Q.Expr("subject:reuni\u00E3o"));
        Assert.Equal(Q.And(Q.Word("\u65E5\u672C\u8A9E"), Q.Word("\u691C\u7D22")), Q.Expr("\u65E5\u672C\u8A9E \u691C\u7D22"));
    }

    [Fact]
    public void MeIsKeptAsAValue() => Assert.Equal(Q.From("me"), Q.Expr("from:me"));

    [Fact]
    public void NeverLoopsOrCrashesOnHostileInput()
    {
        string[] inputs =
        [
            "((((((", "))))))", "{{{{", "}}}}", "\"", "\"\"\"", "-", "--", "---a", "-(-(-(", ":", "::", "from:from:", "from:(((",
            "OR OR OR", "AND", "-OR", "a:(b:(c:(d)))", "\u201C", "(\"", "{\"", "subject:\"", "-\"", "\U0001F642", "from:\U0001F642", "(-)", "{-}",
            "(a OR)", "{a OR}",
        ];
        foreach (var input in inputs)
        {
            _ = QueryParser.ParseWithDiagnostics(input);
        }
    }

    [Fact]
    public void AndFlattensAndDropsEmpties()
    {
        var nested = QueryExpr.Conjunction(
            [Q.Word("a"), QueryExpr.Conjunction([Q.Word("b"), Q.Word("c")]), QueryExpr.Empty, QueryExpr.Disjunction([Q.Word("d"), Q.Word("e")])]);
        Assert.Equal(Q.And(Q.Word("a"), Q.Word("b"), Q.Word("c"), Q.Or(Q.Word("d"), Q.Word("e"))), nested);
    }

    [Fact]
    public void SingleItemGroupsCollapse()
    {
        Assert.Equal(Q.Word("a"), QueryExpr.Conjunction([Q.Word("a")]));
        Assert.Equal(Q.Word("a"), QueryExpr.Disjunction([Q.Word("a"), QueryExpr.Empty]));
        Assert.True(QueryExpr.Conjunction([]).IsEmpty && QueryExpr.Disjunction([]).IsEmpty);
    }

    [Fact]
    public void OrFlattensNestedOr() =>
        Assert.Equal(
            Q.Or(Q.Word("a"), Q.Word("b"), Q.Word("c")),
            QueryExpr.Disjunction([Q.Word("a"), QueryExpr.Disjunction([Q.Word("b"), Q.Word("c")])]));

    [Fact]
    public void NotEliminatesDoubleNegationAndEmpty()
    {
        Assert.Equal(Q.Word("a"), QueryExpr.Negation(QueryExpr.Negation(Q.Word("a"))));
        Assert.True(QueryExpr.Negation(QueryExpr.Empty).IsEmpty);
        Assert.Equal(Q.Not(Q.Word("a")), QueryExpr.Negation(Q.Word("a")));
    }
}
