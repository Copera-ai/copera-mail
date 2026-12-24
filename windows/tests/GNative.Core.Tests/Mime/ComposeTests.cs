using System.Text;
using GNative.Core.Mime;
using static GNative.Core.Tests.Mime.Fixtures;

namespace GNative.Core.Tests.Mime;

internal static class ComposeHelpers
{
    public static readonly string[] MyAddresses = ["sam@example.com", "sam.alias@example.com"];

    public static Mailbox Sam() => new("Sam Tester", "sam@example.com");

    public static Mailbox Ana() => new("Ana Beltr\u00e3o", "ana@example.org");

    /// <summary>A message ready to build, with fixed Message-ID and date (deterministic output).</summary>
    public static OutgoingMessage SimpleMessage() => new(Sam())
    {
        To = [Ana()],
        Subject = "Almo\u00e7o amanh\u00e3?",
        Html = "<div dir=\"ltr\">Oi Ana, vamos almo\u00e7ar amanh\u00e3 \u00e0s 12h?</div>",
        MessageId = "fixed-1@example.com",
        Date = 1_696_354_200,
    };

    public static byte[] PngBytes() => [.. PngMagic, .. Enumerable.Range(0, 200).Select(i => (byte)i)];

    /// <summary>Every line break is CRLF, no line passes 998 bytes and the headers are ASCII.</summary>
    public static void AssertWellFormed(byte[] raw)
    {
        for (var index = 0; index < raw.Length; index++)
        {
            if (raw[index] == 0x0A && (index == 0 || raw[index - 1] != 0x0D))
            {
                Assert.Fail("LF without CR");
            }
        }

        var lineStart = 0;
        for (var index = 0; index <= raw.Length; index++)
        {
            if (index == raw.Length || raw[index] == 0x0A)
            {
                Assert.True(index - lineStart <= 999, "line too long");
                lineStart = index + 1;
            }
        }

        byte[] separator = [0x0D, 0x0A, 0x0D, 0x0A];
        var headerEnd = raw.AsSpan().IndexOf(separator);
        Assert.True(headerEnd >= 0, "no header separator");
        Assert.True(raw.AsSpan(0, headerEnd).ToArray().All(b => b < 0x80), "non-ASCII header");
    }

    /// <summary>The tree of Content-Types, one per line, indented by depth.</summary>
    public static List<string> Structure(byte[] raw)
    {
        var output = new List<string>();
        void Walk(Part part, int depth)
        {
            output.Add(new string(' ', depth * 2) + part.ContentType);
            foreach (var child in part.Children)
            {
                Walk(child, depth + 1);
            }
        }

        Walk(RawParser.Parse(raw).Root, 0);
        return output;
    }

    public static MessageContent Original(string name) => Parse(name);

    public static ComposeContext Context(Signature? signature = null, string? selection = null) =>
        new(Sam(), MyAddresses)
        {
            // The user is in UTC-3.
            UtcOffsetSeconds = -3 * 3_600,
            Signature = signature,
            Selection = selection,
        };

    public static string AsText(byte[] raw) => Lossy(raw);
}

public class BuildTests
{
    private static OutgoingMessage Simple() => ComposeHelpers.SimpleMessage();

    private static string AsText(byte[] raw) => ComposeHelpers.AsText(raw);

    [Fact]
    public void NewMessageIsAlternativeTextAndHtml()
    {
        var built = MessageBuilder.Build(Simple());
        ComposeHelpers.AssertWellFormed(built.Raw);
        Assert.Equal("fixed-1@example.com", built.MessageId);
        Assert.Equal(["multipart/alternative", "  text/plain", "  text/html"], ComposeHelpers.Structure(built.Raw));

        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal("Almo\u00e7o amanh\u00e3?", read.Subject);
        Assert.Equal([ComposeHelpers.Sam()], read.Headers.From);
        Assert.Equal([ComposeHelpers.Ana()], read.Headers.To);
        Assert.Equal("fixed-1@example.com", read.Headers.MessageId);
        Assert.Equal(1_696_354_200, read.Headers.Date?.Unix);
        Assert.Equal("<div dir=\"ltr\">Oi Ana, vamos almo\u00e7ar amanh\u00e3 \u00e0s 12h?</div>", read.Html?.Trim());
        // The text alternative is derived from the HTML.
        Assert.Equal("Oi Ana, vamos almo\u00e7ar amanh\u00e3 \u00e0s 12h?", read.Text?.Trim());
        Assert.Contains("MIME-Version: 1.0\r\n", AsText(built.Raw), StringComparison.Ordinal);
    }

    [Fact]
    public void OutputIsDeterministicWhenIdAndDateAreGiven()
    {
        var first = MessageBuilder.Build(Simple());
        var second = MessageBuilder.Build(Simple());
        Assert.Equal(first.Raw, second.Raw);
        var other = Simple() with { MessageId = "fixed-2@example.com" };
        // Another Message-ID, other boundaries.
        Assert.NotEqual(first.Raw, MessageBuilder.Build(other).Raw);
    }

    [Fact]
    public void MissingIdAndDateAreGenerated()
    {
        var message = Simple() with { MessageId = null, Date = null };
        var one = MessageBuilder.Build(message);
        var two = MessageBuilder.Build(message);
        Assert.NotEqual(one.MessageId, two.MessageId);
        Assert.EndsWith("@example.com", one.MessageId, StringComparison.Ordinal);
        Assert.DoesNotContain(one.MessageId, c => c is '<' or '>' or ' ');
        var read = MessageReader.ParseRaw(one.Raw);
        Assert.Equal(one.MessageId, read.Headers.MessageId);
        Assert.NotNull(read.Headers.Date);
    }

    [Fact]
    public void AnInjectedClockSuppliesNow()
    {
        var clock = new FixedClock(DateTimeOffset.FromUnixTimeSeconds(1_696_354_200));
        var built = MessageBuilder.Build(Simple() with { Date = null }, clock);
        Assert.Equal(1_696_354_200, MessageReader.ParseRaw(built.Raw).Headers.Date?.Unix);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void ExplicitTextAlternativeWinsOverTheDerivedOne()
    {
        var message = Simple() with { Text = "Vers\u00e3o em texto.\nSegunda linha." };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal("Vers\u00e3o em texto.\r\nSegunda linha.", read.Text?.Trim());
    }

    [Fact]
    public void RecipientsAliasAndReplyToHeaders()
    {
        var message = Simple() with
        {
            From = new Mailbox("Sam (work)", "sam@work.example.com"),
            Cc = [new Mailbox("carol@example.net")],
            Bcc = [new Mailbox("Dave, Jr.", "dave@example.net")],
            ReplyTo = new Mailbox("replies@example.com"),
        };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal([new Mailbox("Sam (work)", "sam@work.example.com")], read.Headers.From);
        Assert.Equal([new Mailbox("carol@example.net")], read.Headers.Cc);
        Assert.Equal([new Mailbox("Dave, Jr.", "dave@example.net")], read.Headers.Bcc);
        Assert.Equal([new Mailbox("replies@example.com")], read.Headers.ReplyTo);
    }

    [Fact]
    public void ThreadHeadersAreWritten()
    {
        var message = Simple() with { InReplyTo = "<parent@example.org>", References = ["root@example.org", "parent@example.org"] };
        var read = MessageReader.ParseRaw(MessageBuilder.Build(message).Raw);
        Assert.Equal(["parent@example.org"], read.Headers.InReplyTo);
        Assert.Equal(["root@example.org", "parent@example.org"], read.Headers.References);
    }

    [Fact]
    public void ADraftWithoutRecipientsOrBodyStillBuilds()
    {
        var message = new OutgoingMessage(ComposeHelpers.Sam()) { MessageId = "draft-1@example.com", Date = 0 };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        Assert.Empty(MessageReader.ParseRaw(built.Raw).Headers.To);
    }

    [Fact]
    public void AttachmentsAndInlineImagesFollowTheGmailStructure()
    {
        var pdf = Bytes("%PDF-1.4\nfake pdf content\n");
        var message = Simple() with
        {
            Html = "<div dir=\"ltr\">Veja <img src=\"cid:logo@example.com\"> e o anexo.</div>",
            InlineImages = [new OutgoingInlineImage("logo@example.com", "image/png", "logo.png", ComposeHelpers.PngBytes())],
            Attachments =
            [
                new OutgoingAttachment("relat\u00f3rio final.pdf", "application/pdf", pdf),
                new OutgoingAttachment("notes.txt", "text/plain", Bytes("Notas: a\u00e7\u00e3o\n")),
            ],
        };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        Assert.Equal(
            [
                "multipart/mixed", "  multipart/alternative", "    text/plain", "    multipart/related", "      text/html", "      image/png",
                "  application/pdf", "  text/plain",
            ],
            ComposeHelpers.Structure(built.Raw));

        var read = MessageReader.ParseRaw(built.Raw);
        // The inline image is the one the HTML references, with the bytes intact.
        var logo = Assert.Single(read.InlineImages);
        Assert.Equal("logo@example.com", logo.ContentId);
        Assert.Equal("logo.png", logo.Filename);
        Assert.Equal(ImageData.Embedded(ComposeHelpers.PngBytes()), logo.Data);

        // The attachments, with names (RFC 2231) and content intact.
        Assert.Equal(2, read.Attachments.Count);
        Assert.Equal("relat\u00f3rio final.pdf", read.Attachments[0].Filename);
        Assert.Equal("application/pdf", read.Attachments[0].ContentType);
        Assert.Equal(Disposition.Attachment, read.Attachments[0].Disposition);
        Assert.Equal(pdf, MessageReader.ExtractPart(built.Raw, read.Attachments[0].PartId));
        Assert.Equal("notes.txt", read.Attachments[1].Filename);
        var notes = Lossy(MessageReader.ExtractPart(built.Raw, read.Attachments[1].PartId));
        Assert.Equal("Notas: a\u00e7\u00e3o", notes.Trim());

        // Inline image headers.
        var text = AsText(built.Raw);
        Assert.Contains("Content-ID: <logo@example.com>", text, StringComparison.Ordinal);
        Assert.Contains("Content-Disposition: inline", text, StringComparison.Ordinal);
        Assert.Contains("Content-Disposition: attachment", text, StringComparison.Ordinal);
    }

    [Fact]
    public void InlineImagesWithoutAttachmentsUseRelatedInsideAlternative()
    {
        var message = Simple() with
        {
            Html = "<img src=\"cid:a@example.com\">",
            InlineImages = [new OutgoingInlineImage("a@example.com", "image/png", ComposeHelpers.PngBytes())],
        };
        var built = MessageBuilder.Build(message);
        Assert.Equal(
            ["multipart/alternative", "  text/plain", "  multipart/related", "    text/html", "    image/png"],
            ComposeHelpers.Structure(built.Raw));
        // Without a file name the image is still read as inline.
        Assert.Single(MessageReader.ParseRaw(built.Raw).InlineImages);
    }

    [Fact]
    public void AttachmentsOnlyGoInAMixedWrapper()
    {
        var data = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var message = Simple() with { Attachments = [new OutgoingAttachment("a.bin", "application/octet-stream", data)] };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        Assert.Equal(
            ["multipart/mixed", "  multipart/alternative", "    text/plain", "    text/html", "  application/octet-stream"],
            ComposeHelpers.Structure(built.Raw));
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal(data, MessageReader.ExtractPart(built.Raw, read.Attachments[0].PartId));
    }

    [Fact]
    public void ALargeAttachmentRoundTrips()
    {
        var data = new byte[3_000_000];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(unchecked((uint)i * 2_654_435_761u) >> 13);
        }

        var message = Simple() with { Attachments = [new OutgoingAttachment("big.bin", "application/octet-stream", data)] };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal(data.Length, read.Attachments[0].Size);
        Assert.Equal(data, MessageReader.ExtractPart(built.Raw, read.Attachments[0].PartId));
    }

    [Fact]
    public void BadContentTypesBecomeOctetStream()
    {
        var message = Simple() with
        {
            Attachments = [new OutgoingAttachment("x.dat", "not a type\r\nBcc: evil@example.com", [1, 2, 3])],
        };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        Assert.DoesNotContain("evil@example.com", AsText(built.Raw), StringComparison.Ordinal);
        Assert.Equal("application/octet-stream", MessageReader.ParseRaw(built.Raw).Attachments[0].ContentType);
    }

    [Fact]
    public void HeaderInjectionIsNeutralized()
    {
        var message = Simple() with
        {
            Subject = "Hello\r\nBcc: evil@example.com\r\n\r\nInjected body",
            To = [new Mailbox("Ana\r\nBcc: evil@example.com", "ana@example.org")],
            InReplyTo = "a@x>\r\nBcc: evil@example.com",
            References = ["ok@example.org", "bad id@example.org"],
            Attachments = [new OutgoingAttachment("a\r\nBcc: evil@example.com.txt", "text/plain", Bytes("x"))],
        };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Empty(read.Headers.Bcc);
        Assert.StartsWith("Hello", read.Subject, StringComparison.Ordinal);
        Assert.Equal(["ok@example.org"], read.Headers.References);
        Assert.Empty(read.Headers.InReplyTo);
        // The body is what was asked for, not the injected text.
        Assert.DoesNotContain("Injected body", read.PlainText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-at-sign")]
    [InlineData("a@b@c")]
    [InlineData("a b@example.com")]
    [InlineData("x@y.z\r\nBcc: e@e.e")]
    [InlineData("<a@b.c>")]
    [InlineData("a@b.c,d@e.f")]
    public void InvalidAddressesAreRejected(string bad)
    {
        var message = Simple() with { To = [new Mailbox(bad)] };
        var error = Assert.Throws<MimeException>(() => MessageBuilder.Build(message));
        Assert.Equal(MimeErrorKind.InvalidAddress, error.Kind);
        Assert.Equal(bad, error.Detail);
    }

    [Fact]
    public void InvalidFromCcAndReplyToAreRejected()
    {
        foreach (var message in new[]
        {
            Simple() with { From = new Mailbox("broken") },
            Simple() with { Cc = [new Mailbox("broken")] },
            Simple() with { ReplyTo = new Mailbox("broken") },
        })
        {
            var error = Assert.Throws<MimeException>(() => MessageBuilder.Build(message));
            Assert.Equal(MimeErrorKind.InvalidAddress, error.Kind);
            Assert.Equal("broken", error.Detail);
        }
    }

    [Fact]
    public void UnicodeSurvivesEverywhere()
    {
        var message = Simple() with
        {
            Subject = "\u65e5\u672c\u8a9e\u306e\u4ef6\u540d \u2014 \u2713 \U0001F600",
            To = [new Mailbox("\u5c71\u7530 \u592a\u90ce", "taro@example.net")],
            Html = "<p>\u3053\u3093\u306b\u3061\u306f\u4e16\u754c \U0001F600 \u041f\u0440\u0438\u0432\u0435\u0442</p>",
            Attachments = [new OutgoingAttachment("\u8cc7\u6599 \U0001F600.pdf", "application/pdf", Bytes("%PDF"))],
        };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal("\u65e5\u672c\u8a9e\u306e\u4ef6\u540d \u2014 \u2713 \U0001F600", read.Subject);
        Assert.Equal("\u5c71\u7530 \u592a\u90ce", read.Headers.To[0].Name);
        Assert.Equal("<p>\u3053\u3093\u306b\u3061\u306f\u4e16\u754c \U0001F600 \u041f\u0440\u0438\u0432\u0435\u0442</p>", read.Html?.Trim());
        Assert.Equal("\u8cc7\u6599 \U0001F600.pdf", read.Attachments[0].Filename);
    }

    [Fact]
    public void LongLinesAreWrappedSafely()
    {
        var message = Simple() with
        {
            Html = "<p>" + string.Concat(Enumerable.Repeat("palavra ", 5_000)) + "</p>",
            Subject = string.Concat(Enumerable.Repeat("assunto ", 200)),
        };
        var built = MessageBuilder.Build(message);
        ComposeHelpers.AssertWellFormed(built.Raw);
        var read = MessageReader.ParseRaw(built.Raw);
        Assert.Equal(message.Html, read.Html?.Trim());
        Assert.Equal(message.Subject.Trim(), read.Subject.Trim());
    }

    [Fact]
    public void BoundariesAreDeterministicFromTheMessageId()
    {
        var text = AsText(MessageBuilder.Build(Simple()).Raw);
        // FNV-1a 64 of "fixed-1@example.com".
        var hash = 0xcbf29ce484222325UL;
        foreach (var b in Encoding.UTF8.GetBytes("fixed-1@example.com"))
        {
            hash = unchecked((hash ^ b) * 0x100_0000_01b3UL);
        }

        Assert.Contains($"=_gn_{hash:x16}_alt", text, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildThenReadRoundTrip()
    {
        var message = Simple() with
        {
            Cc = [new Mailbox("carol@example.net")],
            Attachments = [new OutgoingAttachment("a.txt", "text/plain", Bytes("hello"))],
        };
        var built = MessageBuilder.Build(message);
        var decoded = MessageReader.DecodeBase64Url(built.Base64Url);
        Assert.Equal(built.Raw, decoded);
        Assert.DoesNotContain(built.Base64Url, c => c is '=' or '+' or '/');
        var read = MessageReader.ParseRawBase64Url(built.Base64Url);
        Assert.Equal(message.Cc, read.Headers.Cc);
        Assert.Single(read.Attachments);
        Assert.True(read.HasAttachments);
    }
}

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
