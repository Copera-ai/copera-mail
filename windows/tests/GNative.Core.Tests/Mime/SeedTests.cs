using System.Text;
using GNative.Core.Mime;
using static GNative.Core.Tests.Mime.Fixtures;

namespace GNative.Core.Tests.Mime;

public class SeedTests
{
    private static MessageContent Original(string name) => ComposeHelpers.Original(name);

    private static ComposeContext Context(Signature? signature = null, string? selection = null) => ComposeHelpers.Context(signature, selection);

    [Fact]
    public void ReplySeedHasRecipientsSubjectThreadAndAGmailQuote()
    {
        var seed = Compose.Reply(Original("alternative_pt.eml"), Context());
        // The original's Reply-To rules.
        Assert.Equal([new Mailbox("Ana Replies", "replies@example.org")], seed.To);
        Assert.Empty(seed.Cc);
        Assert.Equal(ComposeHelpers.Sam(), seed.From);
        Assert.Equal("Re: Reuni\u00e3o de planejamento", seed.Subject);
        Assert.Equal("alt-pt-1@example.org", seed.InReplyTo);
        Assert.Equal(["thread-0@example.org", "thread-1@example.org", "alt-pt-1@example.org"], seed.References);

        // Attribution in the user's time (09:00 UTC = 06:00).
        Assert.StartsWith("<div dir=\"ltr\"><br></div><br><div class=\"gmail_quote\">", seed.Html, StringComparison.Ordinal);
        Assert.True(
            seed.Html.Contains(
                "<div dir=\"ltr\" class=\"gmail_attr\">On 4 Oct 2023 at 06:00:00, Ana Beltr\u00e3o "
                + "&lt;<a href=\"mailto:ana@example.org\">ana@example.org</a>&gt; wrote:<br></div>",
                StringComparison.Ordinal),
            seed.Html);
        Assert.Contains(
            "<blockquote class=\"gmail_quote\" style=\"margin:0px 0px 0px 0.8ex;border-left:1px solid rgb(204,204,204);padding-left:1ex\">",
            seed.Html,
            StringComparison.Ordinal);
        // The original's HTML body, without the document wrapper.
        Assert.Contains("<div dir=\"ltr\">Ol\u00e1 Sam,<br><br>A reuni\u00e3o de planejamento ser\u00e1 na <b>sexta</b>", seed.Html, StringComparison.Ordinal);
        Assert.EndsWith("</blockquote></div>", seed.Html, StringComparison.Ordinal);
        Assert.Empty(seed.Attachments);
    }

    [Fact]
    public void TheBuiltReplyIsAValidMessageAndTheQuoteIsThere()
    {
        var seed = Compose.Reply(Original("alternative_pt.eml"), Context());
        const string Empty = "<div dir=\"ltr\"><br></div>";
        var at = seed.Html.IndexOf(Empty, StringComparison.Ordinal);
        Assert.True(at >= 0);
        seed = seed with
        {
            Html = seed.Html.Remove(at, Empty.Length).Insert(at, "<div dir=\"ltr\">Confirmado!</div>"),
            MessageId = "reply-1@example.com",
            Date = 1_696_500_000,
        };
        var built = MessageBuilder.Build(seed);
        ComposeHelpers.AssertWellFormed(built.Raw);
        Assert.Equal(["multipart/alternative", "  text/plain", "  text/html"], ComposeHelpers.Structure(built.Raw));

        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal("Re: Reuni\u00e3o de planejamento", read.Subject);
        Assert.Equal("replies@example.org", read.Headers.To[0].Address);
        Assert.Equal(["alt-pt-1@example.org"], read.Headers.InReplyTo);
        Assert.Equal("alt-pt-1@example.org", read.Headers.References[^1]);

        // The new body comes before the quote Gmail's markup carries.
        var html = read.Html!;
        Assert.True(html.IndexOf("Confirmado!", StringComparison.Ordinal) < html.IndexOf("class=\"gmail_quote\"", StringComparison.Ordinal));

        // In the text alternative the quote has "> " and the attribution line comes before.
        var text = read.Text!.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(text.StartsWith("Confirmado!", StringComparison.Ordinal), text);
        Assert.True(text.Contains("wrote:\n\n> Ol\u00e1 Sam,", StringComparison.Ordinal), text);
    }

    [Fact]
    public void ReplyAllIncludesEveryoneButMe()
    {
        var seed = Compose.ReplyAll(Original("alternative_pt.eml"), Context());
        Assert.Equal([new Mailbox("Ana Replies", "replies@example.org")], seed.To);
        Assert.Equal([new Mailbox("Jos\u00e9 Silva", "jose@example.net"), new Mailbox("carol@example.net")], seed.Cc);
        Assert.Equal("Re: Reuni\u00e3o de planejamento", seed.Subject);
    }

    [Fact]
    public void ReplyToAPlainTextMessageQuotesTheText()
    {
        var seed = Compose.Reply(Original("plain.eml"), Context());
        Assert.Equal([new Mailbox("Ana Beltr\u00e3o", "ana@example.org")], seed.To);
        Assert.True(seed.Html.Contains("Hello Sam,<br>", StringComparison.Ordinal), seed.Html);
        Assert.Contains("Just checking in about lunch tomorrow.", seed.Html, StringComparison.Ordinal);
        Assert.Contains("On 3 Oct 2023 at 14:30:00, Ana Beltr\u00e3o", seed.Html, StringComparison.Ordinal);
        Assert.Equal("plain-1@example.org", seed.InReplyTo);
        Assert.Equal(["plain-1@example.org"], seed.References);
    }

    [Fact]
    public void TheInlineImagesOfTheOriginalTravelWithTheReply()
    {
        var seed = Compose.Reply(Original("related_cid.eml"), Context());
        var image = Assert.Single(seed.InlineImages);
        Assert.Equal("logo123@example.org", image.ContentId);
        Assert.True(image.Data.AsSpan().StartsWith(PngMagic));
        Assert.Contains("cid:logo123@example.org", seed.Html, StringComparison.Ordinal);

        seed = seed with { MessageId = "reply-img@example.com", Date = 1 };
        var built = MessageBuilder.Build(seed);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal("logo123@example.org", Assert.Single(read.InlineImages).ContentId);
    }

    [Fact]
    public void SelectionQuotingQuotesOnlyTheSelectedHtml()
    {
        var seed = Compose.Reply(Original("alternative_pt.eml"), Context(selection: "<b>only this part</b>"));
        Assert.Contains("<blockquote class=\"gmail_quote\"", seed.Html, StringComparison.Ordinal);
        Assert.Contains("<b>only this part</b></blockquote>", seed.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("planejamento", seed.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void HostileOriginalHtmlDoesNotBringScriptsIntoTheReply()
    {
        const string Raw = "From: Mallory <mallory@example.net>\r\nSubject: x\r\nMessage-ID: <m@example.net>\r\nContent-Type: text/html\r\n\r\n"
            + "<html><head><script>steal()</script><style>p{}</style></head><body><p>hi</p><script>evil()</script></body></html>";
        var hostile = MessageReader.ParseRaw(Bytes(Raw));
        var seed = Compose.Reply(hostile, Context());
        Assert.False(seed.Html.Contains("<script", StringComparison.Ordinal), seed.Html);
        Assert.DoesNotContain("<style", seed.Html, StringComparison.Ordinal);
        Assert.Contains("<p>hi</p>", seed.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void ForwardSeedInlinesTheOriginalWithoutABlockquote()
    {
        var seed = Compose.Forward(Original("alternative_pt.eml"), Context());
        Assert.Equal("Fwd: Reuni\u00e3o de planejamento", seed.Subject);
        Assert.True(seed.To.Count == 0 && seed.Cc.Count == 0);
        // A forward carries no thread headers.
        Assert.Null(seed.InReplyTo);
        Assert.Empty(seed.References);

        var html = seed.Html;
        Assert.True(
            html.Contains("---------- Forwarded message ---------<br>From: <strong class=\"gmail_sendername\" dir=\"auto\">Ana Beltr\u00e3o</strong>", StringComparison.Ordinal),
            html);
        Assert.Contains("Date: 4 Oct 2023 at 06:00:00<br>", html, StringComparison.Ordinal);
        Assert.Contains("Subject: Reuni\u00e3o de planejamento<br>", html, StringComparison.Ordinal);
        Assert.Contains(
            "To: <span dir=\"auto\">Sam Tester &lt;<a href=\"mailto:sam@example.com\">sam@example.com</a>&gt;</span>, <span dir=\"auto\">Jos\u00e9 Silva",
            html,
            StringComparison.Ordinal);
        Assert.Contains("Cc: <span dir=\"auto\">&lt;<a href=\"mailto:carol@example.net\">carol@example.net</a>&gt;</span><br>", html, StringComparison.Ordinal);
        Assert.Contains("<div dir=\"ltr\">Ol\u00e1 Sam,<br><br>A reuni\u00e3o", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<blockquote", html, StringComparison.Ordinal);
    }

    [Fact]
    public void AForwardIsNotTakenForAQuote()
    {
        var seed = Compose.Forward(Original("alternative_pt.eml"), Context());
        const string Empty = "<div dir=\"ltr\"><br></div>";
        var at = seed.Html.IndexOf(Empty, StringComparison.Ordinal);
        Assert.True(at >= 0);
        seed = seed with { Html = seed.Html.Remove(at, Empty.Length).Insert(at, "<div dir=\"ltr\">FYI</div>") };
        Assert.DoesNotContain("<blockquote", seed.Html, StringComparison.Ordinal);

        seed = seed with { MessageId = "fwd-1@example.com", To = [new Mailbox("bob@example.net")], Date = 5 };
        var built = MessageBuilder.Build(seed);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal("Fwd: Reuni\u00e3o de planejamento", read.Subject);
        Assert.Contains("---------- Forwarded message ---------", read.PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain("\n> ", read.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void ForwardAsAttachmentAttachesTheOriginalMessage()
    {
        var raw = Data("plain.eml");
        var source = MessageReader.ParseRaw(raw);
        var seed = Compose.ForwardAsAttachment(source, raw, Context());
        Assert.Equal("Fwd: Plain greeting", seed.Subject);
        var attachment = Assert.Single(seed.Attachments);
        Assert.Equal("Plain greeting.eml", attachment.Filename);
        Assert.Equal("message/rfc822", attachment.ContentType);
        Assert.Equal(raw, attachment.Data);
        // The body has only the empty line (and the signature, if any).
        Assert.Equal("<div dir=\"ltr\"><br></div>", seed.Html);

        seed = seed with { To = [new Mailbox("bob@example.net")], MessageId = "fwd-att-1@example.com", Date = 7 };
        var built = MessageBuilder.Build(seed);
        ComposeHelpers.AssertWellFormed(built.Raw);
        Assert.Equal(
            ["multipart/mixed", "  multipart/alternative", "    text/plain", "    text/html", "  message/rfc822"],
            ComposeHelpers.Structure(built.Raw));
        // message/rfc822 goes without base64 (only 7bit, 8bit or binary are allowed).
        var text = ComposeHelpers.AsText(built.Raw);
        Assert.Contains("Content-Type: message/rfc822;", text, StringComparison.Ordinal);
        Assert.Contains("Content-Transfer-Encoding: 7bit", text, StringComparison.Ordinal);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal("message/rfc822", read.Attachments[0].ContentType);
        Assert.Equal("Plain greeting.eml", read.Attachments[0].Filename);
        var inner = MessageReader.ParseRaw(MessageReader.ExtractPart(built.Raw, read.Attachments[0].PartId));
        Assert.Equal("Plain greeting", inner.Subject);
        Assert.Equal("plain-1@example.org", inner.Headers.MessageId);
    }

    [Fact]
    public void ForwardAsAttachmentOfANonAsciiMessageStillRoundTrips()
    {
        var raw = Data("alternative_pt.eml");
        var source = MessageReader.ParseRaw(raw);
        var seed = Compose.ForwardAsAttachment(source, raw, Context()) with { MessageId = "fwd-att-2@example.com", Date = 7 };
        var built = MessageBuilder.Build(seed);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        var inner = MessageReader.ParseRaw(MessageReader.ExtractPart(built.Raw, read.Attachments[0].PartId));
        Assert.Equal("Reuni\u00e3o de planejamento", inner.Subject);
        Assert.Equal("Reuni\u00e3o de planejamento.eml", read.Attachments[0].Filename);
    }

    [Fact]
    public void NewMessageGetsTheSignatureWithTheDashesLine()
    {
        var signature = new Signature("<div>Sam Tester<br>Example Corp</div>");
        var seed = Compose.NewMessage(Context(signature: signature));
        Assert.Equal(
            "<div dir=\"ltr\"><br></div><div><br></div><span class=\"gmail_signature_prefix\">-- </span><br>"
            + "<div dir=\"ltr\" class=\"gmail_signature\" data-smartmail=\"gmail_signature\"><div>Sam Tester<br>Example Corp</div></div>",
            seed.Html);
        seed = seed with { To = [new Mailbox("ana@example.org")], MessageId = "sig-1@example.com", Date = 9 };
        var built = MessageBuilder.Build(seed);
        ComposeHelpers.AssertWellFormed(built.Raw);
        // The plain text has the signature separator "-- " (with the space), then the signature.
        var text = MessageReader.ParseRaw(built.Raw).Text!.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(text.Contains("\n-- \nSam Tester\nExample Corp", StringComparison.Ordinal), text);
    }

    [Fact]
    public void SignatureBeforeTheQuoteHasNoDashes()
    {
        var seed = Compose.Reply(Original("alternative_pt.eml"), Context(signature: Signature.BeforeQuote("<div>Sam</div>")));
        var html = seed.Html;
        Assert.DoesNotContain("gmail_signature_prefix", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("class=\"gmail_signature\"", StringComparison.Ordinal) < html.IndexOf("class=\"gmail_quote\"", StringComparison.Ordinal));
    }

    [Fact]
    public void SignatureAfterTheQuoteIsTheDefaultForReplies()
    {
        var seed = Compose.Reply(Original("alternative_pt.eml"), Context(signature: new Signature("<div>Sam</div>")));
        var html = seed.Html;
        Assert.Contains("gmail_signature_prefix", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("class=\"gmail_signature\"", StringComparison.Ordinal) > html.LastIndexOf("</blockquote>", StringComparison.Ordinal));
        Assert.EndsWith("</div></div>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSignatureSitsOnTheExpectedSideOfTheQuote()
    {
        var after = Compose.Reply(Original("alternative_pt.eml"), Context(signature: new Signature("<div>Sam</div>")));
        var before = Compose.Reply(Original("alternative_pt.eml"), Context(signature: Signature.BeforeQuote("<div>Sam</div>")));
        Assert.True(after.Html.IndexOf("gmail_signature\"", StringComparison.Ordinal) > after.Html.IndexOf("class=\"gmail_quote\"", StringComparison.Ordinal));
        Assert.True(before.Html.IndexOf("gmail_signature\"", StringComparison.Ordinal) < before.Html.IndexOf("class=\"gmail_quote\"", StringComparison.Ordinal));
    }
}
