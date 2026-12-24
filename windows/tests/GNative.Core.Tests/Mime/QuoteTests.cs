using System.Diagnostics;
using GNative.Core.Mime;

namespace GNative.Core.Tests.Mime;

public class QuoteHtmlTests
{
    private static QuoteSplit Split(string html) => QuoteDetector.SplitHtml(html);

    [Fact]
    public void GmailQuoteIsCutWithItsAttribution()
    {
        var html = "<div dir=\"ltr\">Sounds good, see you then.</div><br>"
            + "<div class=\"gmail_quote\"><div dir=\"ltr\" class=\"gmail_attr\">On Mon, Oct 2, 2023 at 10:15 AM Ana &lt;<a href=\"mailto:ana@example.com\">ana@example.com</a>&gt; wrote:<br></div>"
            + "<blockquote class=\"gmail_quote\" style=\"margin:0px 0px 0px 0.8ex;border-left:1px solid rgb(204,204,204);padding-left:1ex\">Lunch tomorrow?</blockquote></div>";
        var result = Split(html);
        Assert.Equal(QuoteKind.Gmail, result.Kind);
        Assert.Equal("<div dir=\"ltr\">Sounds good, see you then.</div><br>", result.Body);
        Assert.StartsWith("<div class=\"gmail_quote\">", result.Quoted, StringComparison.Ordinal);
        Assert.Contains("Lunch tomorrow?", result.Quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void NewerGmailContainerClassIsRecognized()
    {
        const string Html = "<div dir=\"ltr\">Reply</div><br><div class=\"gmail_quote gmail_quote_container\"><div dir=\"ltr\" class=\"gmail_attr\">On X wrote:</div><blockquote class=\"gmail_quote\">orig</blockquote></div>";
        var result = Split(Html);
        Assert.Equal(QuoteKind.Gmail, result.Kind);
        Assert.Equal("<div dir=\"ltr\">Reply</div><br>", result.Body);
    }

    [Fact]
    public void LegacyGmailExtraWrapperStillCutsAtTheQuote()
    {
        const string Html = "<div>Thanks!</div><div class=\"gmail_extra\"><br><div class=\"gmail_quote\">On X, Y wrote:<br><blockquote class=\"gmail_quote\">orig</blockquote></div></div>";
        var result = Split(Html);
        Assert.Equal("<div>Thanks!</div><div class=\"gmail_extra\"><br>", result.Body);
        Assert.Equal(QuoteKind.Gmail, result.Kind);
    }

    [Fact]
    public void AppleMailCiteBlockquote()
    {
        const string Html = "<html><body><div>My reply</div><br><blockquote type=\"cite\"><div>On Oct 3, 2023, at 2:30 PM, Ana &lt;ana@example.com&gt; wrote:</div><br class=\"\"><div>Original text</div></blockquote></body></html>";
        var result = Split(Html);
        Assert.Equal(QuoteKind.Cite, result.Kind);
        Assert.Equal("<html><body><div>My reply</div><br>", result.Body);
        Assert.StartsWith("<blockquote type=\"cite\">", result.Quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void OldAppleMailAttributionOutsideTheBlockquoteIsIncluded()
    {
        const string Html = "<div>My reply</div><div>On Oct 3, 2023, at 2:30 PM, Ana wrote:</div><blockquote type=\"cite\">Original</blockquote>";
        var result = Split(Html);
        Assert.Equal("<div>My reply</div>", result.Body);
        Assert.StartsWith("<div>On Oct 3", result.Quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void ThunderbirdCitePrefix()
    {
        const string Html = "<p>Reply here</p><div class=\"moz-cite-prefix\">On 10/3/23 2:30 PM, Ana wrote:<br></div><blockquote type=\"cite\" cite=\"mid:abc@example.com\">Original</blockquote>";
        var result = Split(Html);
        Assert.Equal(QuoteKind.Thunderbird, result.Kind);
        Assert.Equal("<p>Reply here</p>", result.Body);
    }

    [Fact]
    public void OutlookWebReplyIncludesTheHr()
    {
        const string Html = "<div>Reply text</div><div id=\"appendonsend\"></div><hr style=\"display:inline-block;width:98%\" tabindex=\"-1\">"
            + "<div id=\"divRplyFwdMsg\" dir=\"ltr\"><font><b>From:</b> Ana<br><b>Sent:</b> Monday</font></div><div>Original</div>";
        var result = Split(Html);
        Assert.Equal(QuoteKind.Outlook, result.Kind);
        Assert.Equal("<div>Reply text</div>", result.Body);
    }

    [Fact]
    public void OutlookPrefixedIdsAndBorders()
    {
        Assert.Equal(QuoteKind.Outlook, Split("<div>Hi</div><div id=\"x_divRplyFwdMsg\">From: Ana</div>").Kind);
        var bordered = Split("<p>Hi</p><div style=\"border:none;border-top:solid #E1E1E1 1.0pt;padding:3.0pt 0in 0in 0in\"><p class=\"MsoNormal\"><b>From:</b> Ana</p></div>");
        Assert.Equal(QuoteKind.Outlook, bordered.Kind);
        Assert.Equal("<p>Hi</p>", bordered.Body);
        Assert.Equal(QuoteKind.Outlook, Split("<p>Hi</p><div style=\"border:none;border-top:solid #B5C4DF 1.0pt\">From: Ana</div>").Kind);
    }

    [Fact]
    public void YahooQuoted()
    {
        var result = Split("<div>Reply</div><div class=\"yahoo_quoted\" id=\"yiv1\"><div>On Monday, Ana wrote:</div>Original</div>");
        Assert.Equal(QuoteKind.Yahoo, result.Kind);
        Assert.Equal("<div>Reply</div>", result.Body);
    }

    [Fact]
    public void PlainBlockquoteAfterAnAttributionIsAQuote()
    {
        var result = Split("<p>Reply</p><p>On Tuesday, Ana wrote:</p><blockquote>Original</blockquote>");
        Assert.Equal(QuoteKind.Blockquote, result.Kind);
        Assert.Equal("<p>Reply</p>", result.Body);
    }

    [Fact]
    public void ABlockquoteThatIsJustContentIsNotAQuote()
    {
        Assert.Null(Split("<p>As Einstein said:</p><blockquote>Imagination is more important than knowledge.</blockquote><p>Discuss.</p>").Quoted);
        Assert.Null(Split("<p>Intro paragraph with no attribution.</p><blockquote>Just a pull quote.</blockquote>").Quoted);
    }

    [Fact]
    public void ForwardedMessagesAreNotQuotes()
    {
        const string Html = "<div>FYI</div><div class=\"gmail_quote\"><div dir=\"ltr\" class=\"gmail_attr\">---------- Forwarded message ---------<br>From: Ana</div>content</div>";
        Assert.Null(Split(Html).Quoted);
    }

    [Fact]
    public void AMessageThatIsAllQuoteIsNotCut()
    {
        const string Html = "<div class=\"gmail_quote\">On X wrote:<blockquote>orig</blockquote></div>";
        var result = Split(Html);
        Assert.Null(result.Quoted);
        Assert.Equal(Html, result.Body);
        // Only space and breaks before the quote does not count either.
        Assert.Null(Split("<div><br></div><div class=\"gmail_quote\">x</div>").Quoted);
    }

    [Fact]
    public void HtmlWithoutAQuoteIsReturnedWhole()
    {
        const string Html = "<div>Hello <b>world</b></div>";
        var result = Split(Html);
        Assert.Equal(Html, result.Body);
        Assert.Null(result.Quoted);
        Assert.Null(result.Kind);
        Assert.False(QuoteDetector.HasQuotedHtml(Html));
        Assert.Equal(string.Empty, Split(string.Empty).Body);
    }

    [Fact]
    public void TheEarliestMarkerWins() =>
        Assert.Equal(QuoteKind.Yahoo, Split("<div>Reply</div><div class=\"yahoo_quoted\">a<div class=\"gmail_quote\">b</div></div>").Kind);

    [Fact]
    public void ClassAndAttributeMatchingIsCaseInsensitiveAndExact()
    {
        Assert.Equal(QuoteKind.Gmail, Split("<div>Reply</div><DIV CLASS='Gmail_Quote'>x</DIV>").Kind);
        // gmail_quote_foo is not Gmail's class.
        Assert.Null(Split("<div>Reply</div><div class=\"gmail_quote_foo\">x</div>").Quoted);
    }

    [Fact]
    public void DetectionStaysLinearOnHostileHtml()
    {
        var watch = Stopwatch.StartNew();
        // Thousands of blockquotes without attribution.
        Assert.Null(Split("<p>hello</p>" + string.Concat(Enumerable.Repeat("<blockquote>x</blockquote>", 40_000))).Quoted);
        // Thousands of refused candidates (inside a forward).
        _ = Split("<p>note</p><div class=\"gmail_quote\">---------- Forwarded message ---------"
            + string.Concat(Enumerable.Repeat("<blockquote type=\"cite\">x</blockquote>", 40_000)));
        // A false attribution before every blockquote.
        _ = Split("<p>hello</p>" + string.Concat(Enumerable.Repeat("<p>On x wrote:</p><blockquote>y</blockquote>", 20_000)));
        // Lots of text before the first candidate.
        Assert.NotNull(Split(string.Concat(Enumerable.Repeat("word ", 200_000)) + "<div class=\"gmail_quote\">q</div>").Quoted);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }

    [Fact]
    public void HostileHtmlDoesNotCrash()
    {
        foreach (var html in new[]
        {
            "<div class=\"gmail_quote", "<blockquote type=", "<blockquote", "<<<blockquote type=cite>>>", "<div id=\"divRplyFwdMsg\"",
            "<hr><div id=divRplyFwdMsg>", "wrote:<blockquote>", "<blockquote type=\"cite\">only",
        })
        {
            _ = Split(html);
        }
    }
}

public class QuoteTextTests
{
    private static QuoteSplit Split(string text) => QuoteDetector.SplitText(text);

    [Fact]
    public void EnglishAttributionWithQuotedLines()
    {
        const string Text = "Sounds good.\n\nOn Mon, Oct 2, 2023 at 10:15 AM Ana <ana@example.com> wrote:\n> Lunch tomorrow?\n> Noon?\n";
        var result = Split(Text);
        Assert.Equal(QuoteKind.TextAttribution, result.Kind);
        Assert.Equal("Sounds good.\n\n", result.Body);
        Assert.StartsWith("On Mon, Oct 2", result.Quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void AttributionWrappedOverTwoLines()
    {
        const string Text = "Reply\n\nOn Mon, Oct 2, 2023 at 10:15 AM Ana Beltr\u00e3o <ana.beltrao@example.com>\nwrote:\n\n> text\n";
        var result = Split(Text);
        Assert.Equal(QuoteKind.TextAttribution, result.Kind);
        Assert.Equal("Reply\n\n", result.Body);
    }

    [Theory]
    [InlineData("Em seg., 2 de out. de 2023 \u00e0s 10:15, Ana <ana@example.com> escreveu:")]
    [InlineData("El lun, 2 oct 2023 a las 10:15, Ana <ana@example.com> escribi\u00f3:")]
    [InlineData("Le lun. 2 oct. 2023 \u00e0 10:15, Ana <ana@example.com> a \u00e9crit :")]
    [InlineData("Am 02.10.2023 um 10:15 schrieb Ana <ana@example.com>:")]
    [InlineData("Il giorno lun 2 ott 2023 alle ore 10:15 Ana <ana@example.com> ha scritto:")]
    [InlineData("Op ma 2 okt. 2023 om 10:15 schreef Ana <ana@example.com>:")]
    [InlineData("\u0412 \u043f\u043d, 2 \u043e\u043a\u0442. 2023 \u0433. \u0432 10:15, Ana <ana@example.com> \u043d\u0430\u043f\u0438\u0441\u0430\u043b:")]
    [InlineData("Dne po 2. 10. 2023 v 10:15 u\u017eivatel Ana <ana@example.com> napsal:")]
    [InlineData("2023\u5e7410\u67082\u65e5(\u6708) 10:15 Ana <ana@example.com>\u3055\u3093\u306f\u66f8\u304d\u307e\u3057\u305f\uff1a")]
    [InlineData("2023\u5e7410\u67082\u65e5 10:15,Ana <ana@example.com> \u5199\u9053\uff1a")]
    public void AttributionsInOtherLanguages(string attribution)
    {
        var result = Split($"My reply\n\n{attribution}\n> original\n> more\n");
        Assert.True(result.Quoted is not null, attribution);
        Assert.True(result.Body == "My reply\n\n", attribution);
    }

    [Fact]
    public void QuotedBlockWithoutAnAttribution()
    {
        var result = Split("Answer inline.\n\n> first line\n> second line\n\nMore.");
        Assert.Equal(QuoteKind.TextPrefix, result.Kind);
        Assert.Equal("Answer inline.\n\n", result.Body);
    }

    [Fact]
    public void ASingleStrayQuotedLineIsNotAQuote() =>
        Assert.Null(Split("Look at this:\n> just one line\nand then I continue talking about it.").Quoted);

    [Fact]
    public void ASingleQuotedLineAtTheEndIsAQuote() => Assert.Equal(QuoteKind.TextPrefix, Split("Thanks!\n> original one-liner").Kind);

    [Fact]
    public void OriginalMessageSeparator()
    {
        const string Text = "Reply.\n\n-----Original Message-----\nFrom: Ana\nSent: Monday\nTo: Bob\nSubject: Hi\n\nOriginal body";
        var result = Split(Text);
        Assert.Equal(QuoteKind.TextSeparator, result.Kind);
        Assert.Equal("Reply.\n\n", result.Body);
        Assert.StartsWith("-----Original Message-----", result.Quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void OutlookHeaderBlockWithoutASeparator()
    {
        const string Text = "Thanks, will do.\n\nFrom: Ana Beltr\u00e3o <ana@example.com>\nSent: Monday, October 2, 2023 10:15 AM\nTo: Bob <bob@example.com>\nSubject: Lunch\n\nOriginal";
        var result = Split(Text);
        Assert.Equal(QuoteKind.TextSeparator, result.Kind);
        Assert.Equal("Thanks, will do.\n\n", result.Body);
    }

    [Fact]
    public void OutlookUnderscoreLineIsPartOfTheQuote()
    {
        const string Text = "Done.\n\n________________________________\nFrom: Ana\nSent: Monday\nTo: Bob\nSubject: Hi\n";
        Assert.StartsWith("____", Split(Text).Quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalizedOutlookHeaders()
    {
        Assert.NotNull(Split("Ok.\n\nDe: Ana\nEnviado: segunda-feira\nPara: Bob\nAssunto: Almo\u00e7o\n\nOriginal").Quoted);
        Assert.NotNull(Split("Ok.\n\nVon: Ana\nGesendet: Montag\nAn: Bob\nBetreff: Mittag\n\nOriginal").Quoted);
    }

    [Fact]
    public void TwoHeaderLikeLinesAreNotAQuote() =>
        Assert.Null(Split("Notes:\n\nFrom: the team\nTo: everyone\n\nPlease read.").Quoted);

    [Fact]
    public void ForwardedMessageHeadersAreNotAQuote()
    {
        const string Text = "FYI\n\n---------- Forwarded message ---------\nFrom: Ana <ana@example.com>\nDate: Mon, Oct 2, 2023 at 10:15 AM\nSubject: Lunch\nTo: Bob <bob@example.com>\n\nOriginal";
        Assert.Null(Split(Text).Quoted);
    }

    [Fact]
    public void ATextThatIsAllQuoteIsNotCut()
    {
        Assert.Null(Split("> quoted\n> only\n").Quoted);
        Assert.Equal(string.Empty, Split(string.Empty).Body);
        Assert.False(QuoteDetector.HasQuotedText("hello"));
    }

    [Fact]
    public void WindowsLineEndings()
    {
        const string Text = "Reply\r\n\r\nOn Mon, Oct 2, 2023 at 10:15 AM Ana <ana@example.com> wrote:\r\n> hi\r\n> there\r\n";
        var result = Split(Text);
        Assert.Equal("Reply\r\n\r\n", result.Body);
        Assert.StartsWith("On Mon", result.Quoted, StringComparison.Ordinal);
    }

    [Fact]
    public void AttributionWithoutQuotedLinesIsNotCut() =>
        Assert.Null(Split("On Monday Ana wrote:\nthis is not quoted with markers\nand goes on.").Quoted);

    [Fact]
    public void DetectionStaysLinearOnHostileText()
    {
        var watch = Stopwatch.StartNew();
        Assert.Null(Split(string.Concat(Enumerable.Repeat("From: x\n", 100_000))).Quoted);
        _ = Split(string.Concat(Enumerable.Repeat("> a\nb\n", 100_000)));
        Assert.Null(Split(string.Concat(Enumerable.Repeat("On x wrote:\nnot quoted\n", 50_000))).Quoted);
        Assert.Null(Split(new string('x', 2_000_000)).Quoted);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }
}

public class UnsubscribeTests
{
    private static MessageHeaders Headers(string value, string? post = null) =>
        new() { ListUnsubscribe = value, ListUnsubscribePost = post };

    [Fact]
    public void Rfc8058OneClickNeedsHttpsAndThePostHeader()
    {
        var found = Unsubscribe.Parse(Headers(
            "<mailto:unsub@lists.example.com?subject=unsubscribe>, <https://lists.example.com/u/abc123>", "List-Unsubscribe=One-Click"));
        Assert.NotNull(found);
        Assert.Equal("https://lists.example.com/u/abc123", found.OneClick?.AbsoluteUri);
        Assert.Equal("https://lists.example.com/u/abc123", found.Http?.AbsoluteUri);
        var mailto = found.Mailto;
        Assert.NotNull(mailto);
        Assert.Equal("unsub@lists.example.com", mailto.Address);
        Assert.Equal("unsubscribe", mailto.Subject);
        Assert.Null(mailto.Body);
    }

    [Fact]
    public void WithoutThePostHeaderThereIsNoOneClick()
    {
        var found = Unsubscribe.Parse(Headers("<https://lists.example.com/u/abc123>"));
        Assert.NotNull(found);
        Assert.Null(found.OneClick);
        Assert.NotNull(found.Http);
        // The header's POST is not enough for an http link (RFC 8058 requires HTTPS).
        var insecure = Unsubscribe.Parse(Headers("<http://lists.example.com/u/abc123>", "List-Unsubscribe=One-Click"));
        Assert.NotNull(insecure);
        Assert.Null(insecure.OneClick);
        Assert.NotNull(insecure.Http);
    }

    [Fact]
    public void MailtoOnlyWithSubjectAndBodyDecoded()
    {
        var found = Unsubscribe.Parse(Headers("<mailto:leave@example.org?subject=Remove%20me&body=Please+remove%20me>"));
        Assert.NotNull(found);
        Assert.True(found.OneClick is null && found.Http is null);
        var mailto = found.Mailto;
        Assert.NotNull(mailto);
        Assert.Equal("leave@example.org", mailto.Address);
        Assert.Equal("Remove me", mailto.Subject);
        Assert.Equal("Please remove me", mailto.Body);
    }

    [Fact]
    public void UnsupportedSchemesAndGarbageAreIgnored()
    {
        Assert.Null(Unsubscribe.Parse(Headers("<ftp://x.example/u>, <javascript:alert(1)>")));
        Assert.Null(Unsubscribe.Parse(Headers("no brackets here")));
        Assert.Null(Unsubscribe.Parse(new MessageHeaders()));
        Assert.Null(Unsubscribe.Parse(Headers("<mailto:not an address>")));
    }

    [Fact]
    public void ACommaInsideTheUrlDoesNotSplitIt()
    {
        var found = Unsubscribe.Parse(Headers("<https://x.example/u?ids=1,2,3>"));
        Assert.NotNull(found);
        Assert.Equal("https://x.example/u?ids=1,2,3", found.Http?.AbsoluteUri);
    }
}
