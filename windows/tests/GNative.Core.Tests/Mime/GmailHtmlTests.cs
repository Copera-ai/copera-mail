using GNative.Core.Mime;

namespace GNative.Core.Tests.Mime;

public class GmailHtmlTests
{
    private const long Thursday = 1_696_527_000; // 2023-10-05T17:30:00Z

    private static readonly Mailbox Ana = new("Ana Beltr\u00e3o", "ana@example.com");

    [Fact]
    public void FormatsInTheRequestedZone()
    {
        Assert.Equal("5 Oct 2023 at 17:30:00", GmailHtml.FormatQuoteDate(Thursday, 0));
        Assert.Equal("5 Oct 2023 at 14:30:00", GmailHtml.FormatQuoteDate(Thursday, -3 * 3_600));
        Assert.Equal("6 Oct 2023 at 02:30:00", GmailHtml.FormatQuoteDate(Thursday, 9 * 3_600));
    }

    [Fact]
    public void MatchesTheObservedFormat() => Assert.Equal("5 Dec 2025 at 07:05:00", GmailHtml.FormatQuoteDate(1_764_918_300, 0));

    [Fact]
    public void MidnightIsZeroAndSecondsAreKept()
    {
        Assert.Equal("1 Jan 2024 at 00:05:09", GmailHtml.FormatQuoteDate(1_704_067_509, 0));
        Assert.Equal("1 Jan 2024 at 12:00:00", GmailHtml.FormatQuoteDate(1_704_110_400, 0));
    }

    [Fact]
    public void DatesBeforeTheEpochAndFarInTheFutureDoNotCrash()
    {
        Assert.Equal("31 Dec 1969 at 00:00:00", GmailHtml.FormatQuoteDate(-86_400, 0));
        _ = GmailHtml.FormatQuoteDate(long.MaxValue, 3_600);
        _ = GmailHtml.FormatQuoteDate(long.MinValue, -3_600);
    }

    [Fact]
    public void MailboxHtmlLinksTheAddress()
    {
        Assert.Equal("Ana Beltr\u00e3o &lt;<a href=\"mailto:ana@example.com\">ana@example.com</a>&gt;", GmailHtml.Mailbox(Ana));
        Assert.Equal("&lt;<a href=\"mailto:bob@example.org\">bob@example.org</a>&gt;", GmailHtml.Mailbox(new Mailbox("bob@example.org")));
    }

    [Fact]
    public void MailboxHtmlEscapesNames()
    {
        var html = GmailHtml.Mailbox(new Mailbox("<script>\"x\" & co", "a@example.com"));
        Assert.StartsWith("&lt;script&gt;\"x\" &amp; co &lt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void AttributionFollowsTheSpecFormat() =>
        Assert.Equal(
            "On Thu, Oct 5, 2023 at 2:30 PM, Ana Beltr\u00e3o &lt;<a href=\"mailto:ana@example.com\">ana@example.com</a>&gt; wrote:",
            GmailHtml.Attribution("Thu, Oct 5, 2023 at 2:30 PM", Ana));

    [Fact]
    public void AttributionWithoutDate()
    {
        Assert.EndsWith("&gt; wrote:", GmailHtml.Attribution(null, Ana), StringComparison.Ordinal);
        Assert.DoesNotContain("On ", GmailHtml.Attribution(null, Ana)[..3], StringComparison.Ordinal);
    }

    [Fact]
    public void QuoteBlockHasTheGmailStructure() =>
        Assert.Equal(
            "<div class=\"gmail_quote\"><div dir=\"ltr\" class=\"gmail_attr\">On X, Y wrote:<br></div>"
            + "<blockquote class=\"gmail_quote\" style=\"margin:0px 0px 0px 0.8ex;border-left:1px solid rgb(204,204,204);padding-left:1ex\">"
            + "<div>original</div></blockquote></div>",
            GmailHtml.QuoteBlock("On X, Y wrote:", "<div>original</div>"));

    [Fact]
    public void ForwardBlockListsTheOriginalHeadersWithoutABlockquote()
    {
        var header = new ForwardHeader(
            Ana, "Thu, Oct 5, 2023 at 2:30 PM", "Lunch & learn", [new Mailbox("Bob", "bob@example.org")], [new Mailbox("carol@example.net")]);
        var html = GmailHtml.ForwardBlock(header, "<div>original</div>");
        Assert.StartsWith(
            "<div class=\"gmail_quote\"><div dir=\"ltr\" class=\"gmail_attr\">---------- Forwarded message ---------<br>"
            + "From: <strong class=\"gmail_sendername\" dir=\"auto\">Ana Beltr\u00e3o</strong>",
            html,
            StringComparison.Ordinal);
        Assert.Contains("Date: Thu, Oct 5, 2023 at 2:30 PM<br>", html, StringComparison.Ordinal);
        Assert.Contains("Subject: Lunch &amp; learn<br>", html, StringComparison.Ordinal);
        Assert.Contains("To: <span dir=\"auto\">Bob &lt;<a href=\"mailto:bob@example.org\">bob@example.org</a>&gt;</span><br>", html, StringComparison.Ordinal);
        Assert.Contains("Cc: <span dir=\"auto\">&lt;<a href=\"mailto:carol@example.net\">carol@example.net</a>&gt;</span><br>", html, StringComparison.Ordinal);
        Assert.EndsWith("</div><br><br><div>original</div></div>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("blockquote", html, StringComparison.Ordinal);
    }

    [Fact]
    public void SignatureWithAndWithoutDashes()
    {
        Assert.Equal(
            "<div><br></div><span class=\"gmail_signature_prefix\">-- </span><br>"
            + "<div dir=\"ltr\" class=\"gmail_signature\" data-smartmail=\"gmail_signature\"><div>Ana</div></div>",
            GmailHtml.SignatureBlock(new Signature("<div>Ana</div>")));
        Assert.Equal(
            "<div dir=\"ltr\" class=\"gmail_signature\" data-smartmail=\"gmail_signature\"><div>Ana</div></div>",
            GmailHtml.SignatureBlock(Signature.BeforeQuote("<div>Ana</div>")));
    }

    [Fact]
    public void SignatureDefaults()
    {
        var standard = new Signature("x");
        Assert.Equal(SignaturePlacement.AfterQuote, standard.Placement);
        Assert.True(standard.Dashes);
        var before = Signature.BeforeQuote("x");
        Assert.Equal(SignaturePlacement.BeforeQuote, before.Placement);
        Assert.False(before.Dashes);
    }
}

public class SeedPieceTests
{
    private static readonly Mailbox Me = new("Sam Tester", "sam@example.com");
    private static readonly Mailbox Ana = new("Ana Beltr\u00e3o", "ana@example.org");
    private static readonly Mailbox Bob = new("Bob", "bob@example.net");
    private static readonly Mailbox Carol = new("carol@example.net");
    private static readonly string[] Mine = ["sam@example.com", "sam.alias@example.com"];

    private static MessageHeaders Headers(Mailbox from, Mailbox[] to, Mailbox[] cc) =>
        new() { MessageId = "m3@example.org", From = [from], To = to, Cc = cc };

    [Fact]
    public void ReplySubjectAddsThePrefixOnce()
    {
        Assert.Equal("Re: Lunch", Compose.ReplySubject("Lunch"));
        Assert.Equal("Re: Lunch", Compose.ReplySubject("Re: Lunch"));
        Assert.Equal("RE: Lunch", Compose.ReplySubject("RE: Lunch"));
        Assert.Equal("re: Lunch", Compose.ReplySubject("  re: Lunch  "));
        Assert.Equal("Re: ", Compose.ReplySubject(string.Empty));
    }

    [Fact]
    public void ForwardSubjectAddsThePrefixOnce()
    {
        Assert.Equal("Fwd: Lunch", Compose.ForwardSubject("Lunch"));
        Assert.Equal("Fwd: Lunch", Compose.ForwardSubject("Fwd: Lunch"));
        Assert.Equal("FW: Lunch", Compose.ForwardSubject("FW: Lunch"));
        Assert.Equal("Fwd: Re: Lunch", Compose.ForwardSubject("Re: Lunch"));
    }

    [Fact]
    public void ThreadHeadersExtendTheReferences()
    {
        var original = new MessageHeaders { MessageId = "m3@x", References = ["m1@x", "m2@x"], InReplyTo = ["m2@x"] };
        var thread = Compose.ThreadHeaders(original);
        Assert.Equal("m3@x", thread.InReplyTo);
        Assert.Equal(["m1@x", "m2@x", "m3@x"], thread.References);
    }

    [Fact]
    public void ThreadHeadersFallBackToInReplyTo()
    {
        var original = new MessageHeaders { MessageId = "m2@x", InReplyTo = ["m1@x"] };
        Assert.Equal(["m1@x", "m2@x"], Compose.ThreadHeaders(original).References);
    }

    [Fact]
    public void ThreadHeadersOfAFirstMessage()
    {
        var thread = Compose.ThreadHeaders(new MessageHeaders { MessageId = "m1@x" });
        Assert.Equal("m1@x", thread.InReplyTo);
        Assert.Equal(["m1@x"], thread.References);
        var empty = Compose.ThreadHeaders(new MessageHeaders());
        Assert.Null(empty.InReplyTo);
        Assert.Empty(empty.References);
    }

    [Fact]
    public void ThreadHeadersDedupeAndCapTheReferences()
    {
        var original = new MessageHeaders { MessageId = "m41@x", References = Enumerable.Range(1, 40).Select(i => $"m{i}@x").ToList() };
        var references = Compose.ThreadHeaders(original).References;
        Assert.Equal(25, references.Count);
        Assert.Equal("m1@x", references[0]);
        Assert.Equal("m18@x", references[1]);
        Assert.Equal("m41@x", references[^1]);

        var repeated = new MessageHeaders { MessageId = "a@x", References = ["a@x", "b@x", "a@x"] };
        Assert.Equal(["a@x", "b@x"], Compose.ThreadHeaders(repeated).References);
    }

    [Fact]
    public void ReplyGoesToTheSender()
    {
        var context = new ComposeContext(Me, Mine);
        var (to, cc) = Compose.ReplyRecipients(Headers(Ana, [Me, Bob], [Carol]), context, replyAll: false);
        Assert.Equal([Ana], to);
        Assert.Empty(cc);
    }

    [Fact]
    public void ReplyPrefersReplyTo()
    {
        var context = new ComposeContext(Me, Mine);
        var original = Headers(Ana, [Me], []) with { ReplyTo = [new Mailbox("list@example.org")] };
        Assert.Equal([new Mailbox("list@example.org")], Compose.ReplyRecipients(original, context, replyAll: false).To);
    }

    [Fact]
    public void ReplyAllAddsEveryoneButMe()
    {
        var context = new ComposeContext(Me, Mine);
        var original = Headers(Ana, [Me, Bob], [Carol, new Mailbox("SAM.ALIAS@example.com")]);
        var (to, cc) = Compose.ReplyRecipients(original, context, replyAll: true);
        Assert.Equal([Ana], to);
        Assert.Equal([Bob, Carol], cc);
    }

    [Fact]
    public void ReplyAllDoesNotRepeatPeopleAlreadyInTo()
    {
        var context = new ComposeContext(Me, Mine);
        var original = Headers(Ana, [Me, Bob], [Carol]) with { ReplyTo = [Bob] };
        var (to, cc) = Compose.ReplyRecipients(original, context, replyAll: true);
        Assert.Equal([Bob], to);
        Assert.Equal([Carol], cc);
    }

    [Fact]
    public void ReplyingToMyOwnMessageGoesToItsRecipients()
    {
        var context = new ComposeContext(Me, Mine);
        var original = Headers(Me, [Ana, Bob], [Carol]);
        var single = Compose.ReplyRecipients(original, context, replyAll: false);
        Assert.Equal([Ana, Bob], single.To);
        Assert.Empty(single.Cc);
        var everyone = Compose.ReplyRecipients(original, context, replyAll: true);
        Assert.Equal([Ana, Bob], everyone.To);
        Assert.Equal([Carol], everyone.Cc);
    }

    [Fact]
    public void ReplyingToANoteToMyselfKeepsMe()
    {
        var context = new ComposeContext(Me, Mine);
        Assert.Equal([Me], Compose.ReplyRecipients(Headers(Me, [Me], []), context, replyAll: true).To);
    }

    [Fact]
    public void TheSelectedFromAliasAlsoCountsAsMe()
    {
        var alias = new Mailbox("Sam (work)", "sam@work.example.com");
        var context = new ComposeContext(alias, ["sam@example.com"]);
        Assert.Equal([Bob], Compose.ReplyRecipients(Headers(Ana, [alias, Bob], []), context, replyAll: true).Cc);
    }

    [Fact]
    public void ReplyFromPicksTheAliasThatReceivedTheMessage()
    {
        var work = new Mailbox("Sam (work)", "sam@work.example.com");
        Mailbox[] aliases = [Me, work];
        Assert.Equal(work, Compose.ReplyFromAlias(Headers(Ana, [Bob, work], []), aliases, Me));
        Assert.Equal(Me, Compose.ReplyFromAlias(Headers(Ana, [Me], []), aliases, Me));
        Assert.Equal(Me, Compose.ReplyFromAlias(Headers(Ana, [Bob], []), aliases, Me));
        Assert.Equal(work, Compose.ReplyFromAlias(Headers(Ana, [Bob], [work]), aliases, Me));
    }

    [Fact]
    public void EmlFilenamesAreSafe()
    {
        Assert.Equal("Lunch tomorrow-.eml", Compose.EmlFilename("Lunch tomorrow?"));
        Assert.Equal("a-b-c-d.eml", Compose.EmlFilename("a/b\\c:d"));
        Assert.Equal("message.eml", Compose.EmlFilename(string.Empty));
        Assert.Equal("message.eml", Compose.EmlFilename("..."));
        Assert.Equal("Relat\u00f3rio final.eml", Compose.EmlFilename("Relat\u00f3rio final"));
        Assert.True(Compose.EmlFilename(new string('x', 500)).Length <= 124);
        Assert.Equal("line-break.eml", Compose.EmlFilename("line\nbreak"));
    }

    [Fact]
    public void EditorHtmlOrdersQuoteAndSignature()
    {
        var after = new Signature("<div>Sig</div>");
        var before = Signature.BeforeQuote("<div>Sig</div>");
        const string Empty = "<div dir=\"ltr\"><br></div>";
        var sigAfter = GmailHtml.SignatureBlock(after);
        var sigBefore = GmailHtml.SignatureBlock(before);
        Assert.Equal($"{Empty}<br><Q>{sigAfter}", Compose.EditorHtml("<Q>", after));
        Assert.Equal($"{Empty}{sigBefore}<br><Q>", Compose.EditorHtml("<Q>", before));
        Assert.Equal($"{Empty}<br><Q>", Compose.EditorHtml("<Q>", null));
        Assert.Equal($"{Empty}{sigAfter}", Compose.EditorHtml(null, after));
        Assert.Equal(Empty, Compose.EditorHtml(null, null));
    }
}
