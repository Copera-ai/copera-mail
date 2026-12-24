using GNative.Core.Model;
using GNative.Core.Search;
using Xunit;

namespace GNative.Core.Tests.Search;

/// <summary>Ported from the Swift <c>NarrowTests</c> and <c>MapperTests</c> (string half).</summary>
public sealed class NarrowTests
{
    [Fact]
    public async Task SuggestsTheTopSenderAttachmentAndLabelUpToThree()
    {
        using var harness = new Harness();
        await harness.Store.ReplaceLabelsAsync(
            harness.AccountA.Id,
            [
                new Label("L1", harness.AccountA.Id, "Work Stuff"),
                new Label("INBOX", harness.AccountA.Id, "INBOX", LabelKind.System),
            ]);
        var pdf = new[] { new Attachment("1", filename: "a.pdf", size: 1) };
        await harness.PutAsync("1", daysAgo: 1, labels: ["INBOX", "L1", "UNREAD"], subject: "budget", from: "boss@example.test", attachments: pdf);
        await harness.PutAsync("2", daysAgo: 2, labels: ["INBOX"], subject: "budget", from: "boss@example.test");
        await harness.PutAsync("3", daysAgo: 3, labels: ["INBOX"], subject: "budget", from: "other@example.test");
        var outcome = await harness.SearchAsync("budget");
        Assert.Equal(["from:boss@example.test", "has:attachment", "label:work-stuff"], outcome.Suggestions.Select(item => item.OperatorText).ToList());
        Assert.Equal([NarrowKind.Sender, NarrowKind.Attachment, NarrowKind.Label], outcome.Suggestions.Select(item => item.Kind).ToList());
        Assert.True(outcome.Suggestions[0].MatchCount == 2 && outcome.Suggestions[0].Title == "Boss Test");
        Assert.Equal("budget from:boss@example.test", outcome.Suggestions[0].AppliedTo("budget"));
    }

    [Fact]
    public async Task DoesNotSuggestOperatorsAlreadyInTheQuery()
    {
        using var harness = new Harness();
        var pdf = new[] { new Attachment("1", filename: "a.pdf", size: 1) };
        await harness.PutAsync("1", daysAgo: 1, subject: "budget", from: "boss@example.test", attachments: pdf);
        await harness.PutAsync("2", daysAgo: 2, labels: ["INBOX", "UNREAD"], subject: "budget", from: "boss@example.test");
        var outcome = await harness.SearchAsync("budget from:boss has:attachment");
        Assert.Empty(outcome.Suggestions);
        var single = await harness.SearchAsync("budget from:boss");
        Assert.Equal([NarrowKind.Attachment, NarrowKind.Unread], single.Suggestions.Select(item => item.Kind).ToList());
    }

    [Fact]
    public async Task NoSuggestionsForASingleResult()
    {
        using var harness = new Harness();
        await harness.PutAsync("1", daysAgo: 1, subject: "lonely");
        Assert.Empty((await harness.SearchAsync("lonely")).Suggestions);
    }

    [Fact]
    public void HighlightTermsAreThePositiveText()
    {
        var terms = QueryParser.Parse("budget \"final draft\" -spam subject:Review from:ana has:attachment +exact Budget").Expression.HighlightTerms;
        Assert.Equal(["budget", "final draft", "Review", "exact"], terms);
        Assert.Empty(QueryParser.Parse("-(a b)").Expression.HighlightTerms);
    }

    [Fact]
    public void HighlighterIgnoresCaseAndAccentsAndMergesOverlaps()
    {
        const string Text = "Reuni\u00E3o de Or\u00E7amento: reuniao final";
        var ranges = SearchHighlighter.Ranges(["reuniao", "ORCAMENTO", "uni"], Text);
        Assert.Equal(["Reuni\u00E3o", "Or\u00E7amento", "reuniao"], ranges.Select(range => Text.Substring(range.Start, range.Length)).ToList());
        Assert.Empty(SearchHighlighter.Ranges(["zzz", string.Empty], Text));
    }

    [Fact]
    public void ParsesAddressLists()
    {
        var list = HeaderParsing.ParseAddresses("\"Doe, Jane\" <jane@example.test>, bob@example.test, Ana <ana@example.test>, junk");
        Assert.Equal(
            [new EmailAddress("jane@example.test", "Doe, Jane"), new EmailAddress("bob@example.test"), new EmailAddress("ana@example.test", "Ana")],
            list);
        Assert.Empty(HeaderParsing.ParseAddresses(string.Empty));
    }

    [Fact]
    public void ParsesRfc2822Dates()
    {
        var date = HeaderParsing.ParseDate("Tue, 14 Nov 2023 22:13:20 +0000 (UTC)");
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), date);
        Assert.Null(HeaderParsing.ParseDate("not a date"));
    }
}
