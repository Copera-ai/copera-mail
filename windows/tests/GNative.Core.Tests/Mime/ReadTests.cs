using System.Text;
using System.Text.Json.Nodes;
using GNative.Core.Mime;
using static GNative.Core.Tests.Mime.Fixtures;

namespace GNative.Core.Tests.Mime;

public class ReadRawTests
{
    private static bool StartsWith(byte[] data, byte[] prefix) => data.AsSpan().StartsWith(prefix);

    private static bool StartsWith(byte[] data, string prefix) => StartsWith(data, Bytes(prefix));

    [Fact]
    public void PlainTextMessage()
    {
        var message = Parse("plain.eml");
        Assert.Equal("Plain greeting", message.Subject);
        Assert.Contains("Just checking in about lunch", message.Text, StringComparison.Ordinal);
        Assert.Null(message.Html);
        Assert.Empty(message.Attachments);
        Assert.Empty(message.InlineImages);
        Assert.Empty(message.Calendars);

        var headers = message.Headers;
        Assert.Equal("plain-1@example.org", headers.MessageId);
        Assert.Equal("Ana Beltr\u00e3o", headers.From[0].Name);
        Assert.Equal("ana@example.org", headers.From[0].Address);
        Assert.Equal("sam@example.com", headers.To[0].Address);
        var date = headers.Date;
        Assert.NotNull(date);
        Assert.Equal(1_696_354_200, date.Value.Unix);
        Assert.Equal(-180, date.Value.OffsetMinutes);
    }

    [Fact]
    public void AlternativeWithEncodedHeadersAndQuotedPrintable()
    {
        var message = Parse("alternative_pt.eml");
        var headers = message.Headers;
        Assert.Equal("Reuni\u00e3o de planejamento", message.Subject);
        Assert.Equal("Ana Beltr\u00e3o", headers.From[0].Name);
        Assert.Equal(2, headers.To.Count);
        Assert.Equal("Jos\u00e9 Silva", headers.To[1].Name);
        Assert.Equal("jose@example.net", headers.To[1].Address);
        Assert.Equal("carol@example.net", headers.Cc[0].Address);
        Assert.Equal("replies@example.org", headers.ReplyTo[0].Address);
        Assert.Equal(["thread-0@example.org"], headers.InReplyTo);
        Assert.Equal(["thread-0@example.org", "thread-1@example.org"], headers.References);

        Assert.Contains("A reuni\u00e3o de planejamento ser\u00e1 na sexta \u00e0s 15h. A\u00e7\u00e3o necess\u00e1ria", message.Text, StringComparison.Ordinal);
        Assert.Contains("<b>sexta</b> \u00e0s 15h", message.Html, StringComparison.Ordinal);
        Assert.Empty(message.Attachments);
    }

    [Fact]
    public void InlineImagesAreTheOnesTheHtmlReferences()
    {
        var message = Parse("related_cid.eml");
        Assert.Contains("cid:logo123@example.org", message.Html, StringComparison.Ordinal);
        Assert.Contains("[image: Logo]", message.Text, StringComparison.Ordinal);

        var logo = Assert.Single(message.InlineImages);
        Assert.Equal("logo123@example.org", logo.ContentId);
        Assert.Equal("image/png", logo.ContentType);
        Assert.Equal("logo.png", logo.Filename);
        Assert.Equal("1.1", logo.PartId);
        var data = logo.Data.EmbeddedBytes;
        Assert.NotNull(data);
        Assert.True(StartsWith(data, PngMagic));
        Assert.Equal(data.Length, logo.Size);
        Assert.Equal("1.1", message.FindInlineImage("<LOGO123@example.org>")?.PartId);

        // The one nobody references is a plain attachment (with its Content-ID kept).
        var unused = Assert.Single(message.Attachments);
        Assert.Equal("unused.png", unused.Filename);
        Assert.Equal("unused456@example.org", unused.ContentId);
        Assert.Equal("1.2", unused.PartId);
        Assert.Equal(Disposition.Inline, unused.Disposition);
    }

    [Fact]
    public void AttachmentMetadataNamesTypesSizesAndPartIds()
    {
        var raw = Data("attachments.eml");
        var message = MessageReader.ParseRaw(raw);
        Assert.Equal("Please see the attached files.", message.Text?.Trim());
        Assert.Contains("<div dir=\"ltr\">Please see", message.Html, StringComparison.Ordinal);
        Assert.Empty(message.InlineImages);

        var attachments = message.Attachments;
        Assert.Equal(3, attachments.Count);

        var pdf = attachments[0];
        Assert.Equal("report.pdf", pdf.Filename);
        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.Equal("1", pdf.PartId);
        Assert.Equal(Disposition.Attachment, pdf.Disposition);
        var pdfBytes = MessageReader.ExtractPart(raw, pdf.PartId);
        Assert.True(StartsWith(pdfBytes, "%PDF-1.4"));
        Assert.Equal(pdfBytes.Length, pdf.Size);

        // ISO-8859-1 text: the size is that of the original bytes, and extraction returns those bytes.
        var notes = attachments[1];
        Assert.Equal("notas.txt", notes.Filename);
        Assert.Equal("text/plain", notes.ContentType);
        Assert.Equal("2", notes.PartId);
        var notesBytes = MessageReader.ExtractPart(raw, notes.PartId);
        Assert.Equal(notesBytes.Length, notes.Size);
        Assert.Contains((byte)0xE7, notesBytes);
        Assert.Null(TextUtil.ValidUtf8(notesBytes));

        // RFC 2231 / RFC 2047 name.
        var photo = attachments[2];
        Assert.Equal("relat\u00f3rio final.png", photo.Filename);
        Assert.Equal("image/png", photo.ContentType);
        Assert.True(StartsWith(MessageReader.ExtractPart(raw, "3"), PngMagic));
    }

    [Fact]
    public void CharsetsAreDecoded()
    {
        Assert.Equal("Ol\u00e1, a\u00e7\u00e3o! Reuni\u00e3o \u00e0s 15h - n\u00e3o falte.", Parse("latin1.eml").Text?.Trim());
        Assert.Equal("\u201cSmart quotes\u201d and a price: 5\u20ac", Parse("windows1252.eml").Text?.Trim());
        var sjis = Parse("shift_jis.eml");
        Assert.Equal("\u3053\u3093\u306b\u3061\u306f\u3001\u4e16\u754c\u3002\u4f1a\u8b70\u306f\u91d1\u66dc\u65e5\u3067\u3059\u3002", sjis.Text?.Trim());
        Assert.Equal("\u3053\u3093\u306b\u3061\u306f", sjis.Subject);
        Assert.Equal("Hello, \u2603 and \u00e5\u00e4\u00f6", Parse("utf16.eml").Text?.Trim());
    }

    [Fact]
    public void CalendarInviteParts()
    {
        var message = Parse("calendar_invite.eml");
        var invite = Assert.Single(message.Calendars);
        Assert.Equal("REQUEST", invite.Method);
        Assert.Equal("0.2", invite.PartId);
        Assert.Contains("SUMMARY:Planning meeting", invite.Text, StringComparison.Ordinal);
        Assert.Contains("ORGANIZER;CN=Ana Beltr\u00e3o", invite.Text, StringComparison.Ordinal);
        Assert.Contains("METHOD:REQUEST", invite.Text, StringComparison.Ordinal);
        // The inline invite is not an attachment; the invite.ics that comes with it is.
        var file = Assert.Single(message.Attachments);
        Assert.Equal("invite.ics", file.Filename);
        Assert.Equal("application/ics", file.ContentType);
        Assert.Contains("<b>Planning meeting</b>", message.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void ForwardedMessageIsAnAttachmentThatCanBeExtracted()
    {
        var raw = Data("forwarded_message.eml");
        var message = MessageReader.ParseRaw(raw);
        Assert.Equal("FYI, see the attached message.", message.Text?.Trim());
        var attached = Assert.Single(message.Attachments);
        Assert.Equal("message/rfc822", attached.ContentType);
        Assert.Equal("Original subject.eml", attached.Filename);
        var inner = MessageReader.ParseRaw(MessageReader.ExtractPart(raw, attached.PartId));
        Assert.Equal("Original subject", inner.Subject);
        Assert.Contains("The original message body.", inner.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlOnlyMessageDerivesItsPlainText()
    {
        var message = Parse("html_only.eml");
        Assert.Null(message.Text);
        Assert.Contains("<p>Big <b>sale</b> today &amp; tomorrow!</p>", message.Html, StringComparison.Ordinal);
        Assert.Equal("Big sale today & tomorrow!\n\nCaf\u00e9 discounts.", message.PlainText);
    }

    [Fact]
    public void BrokenMimeIsReadAsWellAsPossible()
    {
        var message = Parse("malformed.eml");
        Assert.Contains("The first part is fine.", message.Text, StringComparison.Ordinal);
        Assert.Contains("The second part never ends", message.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void RawFieldFromTheGmailApiIsBase64Url()
    {
        var raw = Data("alternative_pt.eml");
        var encoded = MessageReader.EncodeBase64Url(raw);
        var fromApi = MessageReader.ParseRawBase64Url(encoded);
        Assert.Equal(Snapshot.Of(MessageReader.ParseRaw(raw)), Snapshot.Of(fromApi));
        // With padding too.
        var padded = encoded + new string('=', (4 - (encoded.Length % 4)) % 4);
        Assert.Equal(Snapshot.Of(fromApi), Snapshot.Of(MessageReader.ParseRawBase64Url(padded)));
        var error = Assert.Throws<MimeException>(() => MessageReader.ParseRawBase64Url("***"));
        Assert.Equal(MimeErrorKind.InvalidBase64, error.Kind);
    }

    [Fact]
    public void ErrorsAreTyped()
    {
        Assert.Equal(MimeErrorKind.NotAMessage, Assert.Throws<MimeException>(() => MessageReader.ParseRaw([])).Kind);
        Assert.Equal(MimeErrorKind.NotAMessage, Assert.Throws<MimeException>(() => MessageReader.ParseRaw(Bytes("hello world"))).Kind);
        var raw = Data("attachments.eml");
        foreach (var part in new[] { "9", "x", "1.0", "0.9", "-1", "0.0.0", "1.", ".1", "0", string.Empty })
        {
            var error = Assert.Throws<MimeException>(() => MessageReader.ExtractPart(raw, part));
            Assert.Equal(MimeErrorKind.PartNotFound, error.Kind);
            Assert.Equal(part, error.Detail);
        }
    }
}

/// <summary>Every field of a message that value comparison needs (records hold lists by reference).</summary>
internal static class Snapshot
{
    public static string Of(MessageContent m) => string.Join(
        "\n",
        m.Headers.Subject,
        string.Join(",", m.Headers.From),
        string.Join(",", m.Headers.To),
        string.Join(",", m.Headers.Cc),
        string.Join(",", m.Headers.References),
        m.Headers.Date,
        m.Headers.MessageId,
        m.Text,
        m.Html,
        string.Join(";", m.Attachments.Select(a => $"{a.PartId}|{a.Filename}|{a.ContentType}|{a.Size}|{a.Disposition}|{a.ContentId}|{a.AttachmentId}")),
        string.Join(";", m.InlineImages.Select(i => $"{i.PartId}|{i.ContentId}|{i.ContentType}|{i.Size}|{i.Filename}")),
        string.Join(";", m.Calendars.Select(c => $"{c.PartId}|{c.Method}|{c.Text}")));
}

public class ReadFullTests
{
    /// <summary>The fields raw and full must have equal for the same message.</summary>
    private static string Comparable(MessageContent m) => string.Join(
        "\n",
        m.Headers.Subject,
        string.Join(",", m.Headers.From),
        string.Join(",", m.Headers.To),
        m.Headers.Date,
        m.Headers.MessageId,
        m.Text?.Trim(),
        m.Html?.Trim(),
        string.Join(";", m.Attachments.Select(a => $"{a.PartId}|{a.Filename ?? string.Empty}|{a.ContentType}|{a.Size}|{a.Disposition}")),
        string.Join(";", m.InlineImages.Select(i => $"{i.PartId}|{i.ContentId}|{i.ContentType}|{i.Size}")));

    [Fact]
    public void FullAndRawGiveTheSameContentForTheAttachmentsMessage()
    {
        var fromRaw = Parse("attachments.eml");
        var fromFull = MessageReader.ParseFull(Data("gmail_full_attachments.json"));
        Assert.Equal(Comparable(fromRaw), Comparable(fromFull));

        // What only full knows: each attachment's attachmentId.
        var ids = fromFull.Attachments.Select(a => a.AttachmentId).OfType<string>().ToList();
        Assert.Equal(["ANGjdJ_pdf_attachment_id", "ANGjdJ_txt_attachment_id", "ANGjdJ_png_attachment_id"], ids);
        Assert.All(fromRaw.Attachments, a => Assert.Null(a.AttachmentId));
    }

    [Fact]
    public void FullRelatedHasEmbeddedAndRemoteInlineImages()
    {
        var message = MessageReader.ParseFull(Data("gmail_full_related.json"));
        Assert.Contains("cid:logo123@example.org", message.Html, StringComparison.Ordinal);
        var logo = Assert.Single(message.InlineImages);
        Assert.Equal("logo123@example.org", logo.ContentId);
        Assert.Equal("1.1", logo.PartId);
        var data = logo.Data.EmbeddedBytes;
        Assert.NotNull(data);
        Assert.True(data.AsSpan().StartsWith(PngMagic));

        // The image the HTML does not use stays an attachment, by reference.
        var unused = Assert.Single(message.Attachments);
        Assert.Equal("unused.png", unused.Filename);
        Assert.Equal("ANGjdJ_unused_id", unused.AttachmentId);
        Assert.Equal("1.2", unused.PartId);

        // Same content as reading the raw of the same message.
        Assert.Equal(Comparable(Parse("related_cid.eml")), Comparable(message));
    }

    [Fact]
    public void FullRemoteInlineImageWhenTheImageIsReferenced()
    {
        var json = JsonNode.Parse(Data("gmail_full_related.json"))!.AsObject();
        var body = json["parts"]![1]!["parts"]![0]!["body"]!.AsObject();
        // The HTML now references the image that came by attachmentId too.
        body["data"] = MessageReader.EncodeBase64Url(Bytes("<img src=\"cid:unused456@example.org\">"));
        var message = MessageReader.ParseFull(Encoding.UTF8.GetBytes(json.ToJsonString()));
        var remote = message.InlineImages.First(i => i.ContentId == "unused456@example.org");
        Assert.Equal(ImageData.Remote("ANGjdJ_unused_id"), remote.Data);
    }

    [Fact]
    public void FullCharsetBytesAreDecodedWithTheDeclaredCharset()
    {
        var fromFull = MessageReader.ParseFull(Data("gmail_full_latin1.json"));
        var fromRaw = Parse("latin1.eml");
        Assert.Equal(fromRaw.Text?.Trim(), fromFull.Text?.Trim());
        Assert.Equal("Ol\u00e1, a\u00e7\u00e3o! Reuni\u00e3o \u00e0s 15h - n\u00e3o falte.", fromFull.Text?.Trim());
    }

    [Fact]
    public void FullAcceptsTheMessageObjectOrJustThePayload()
    {
        var wrapped = Data("gmail_full_attachments.json");
        var payload = JsonNode.Parse(wrapped)!["payload"]!;
        var fromWrapped = MessageReader.ParseFull(wrapped);
        var fromPayload = MessageReader.ParseFull(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        Assert.Equal(Snapshot.Of(fromWrapped), Snapshot.Of(fromPayload));
    }

    [Fact]
    public void FullErrorsAreTyped()
    {
        foreach (var text in new[] { "not json", "[1,2]" })
        {
            var error = Assert.Throws<MimeException>(() => MessageReader.ParseFull(Bytes(text)));
            Assert.Equal(MimeErrorKind.InvalidPayload, error.Kind);
        }

        const string BadData = """{"mimeType":"text/plain","body":{"size":3,"data":"@@@"}}""";
        Assert.Equal(MimeErrorKind.InvalidBase64, Assert.Throws<MimeException>(() => MessageReader.ParseFull(Bytes(BadData))).Kind);
        // An empty object is an empty message, not an error.
        var empty = MessageReader.ParseFull(Bytes("{}"));
        Assert.Null(empty.Text);
        Assert.Null(empty.Html);
    }

    [Fact]
    public void HeaderNamesWithInjectionAreSkipped()
    {
        const string Json = """{"headers":[{"name":"X-Bad: y","value":"1"},{"name":"","value":"2"},{"name":"Subject","value":"ok"}],"mimeType":"text/plain"}""";
        Assert.Equal("ok", MessageReader.ParseFull(Bytes(Json)).Subject);
    }
}

public class RobustnessTests
{
    private static readonly string[] FixtureNames =
    [
        "plain.eml", "alternative_pt.eml", "related_cid.eml", "attachments.eml", "latin1.eml", "windows1252.eml", "shift_jis.eml",
        "utf16.eml", "calendar_invite.eml", "forwarded_message.eml", "html_only.eml", "malformed.eml",
    ];

    private static void TryParse(byte[] data)
    {
        try
        {
            MessageReader.ParseRaw(data);
        }
        catch (MimeException)
        {
            // A typed failure is fine; only crashes matter here.
        }
    }

    [Fact]
    public void TruncatedMessagesNeverCrash()
    {
        foreach (var name in FixtureNames)
        {
            var data = Data(name);
            for (var end = 0; end <= data.Length; end += 5)
            {
                TryParse(data[..end]);
            }
        }
    }

    [Fact]
    public void CorruptedMessagesNeverCrash()
    {
        ulong state = 0x1234_5678_9abc_def0;
        int Next()
        {
            unchecked
            {
                state = (state * 6_364_136_223_846_793_005UL) + 1_442_695_040_888_963_407UL;
            }

            return (int)(state >> 33);
        }

        foreach (var name in FixtureNames)
        {
            var original = Data(name);
            for (var round = 0; round < 60; round++)
            {
                var data = (byte[])original.Clone();
                for (var i = 0; i < 8; i++)
                {
                    data[Next() % data.Length] = (byte)(Next() % 256);
                }

                MessageContent message;
                try
                {
                    message = MessageReader.ParseRaw(data);
                }
                catch (MimeException)
                {
                    continue;
                }

                _ = message.PlainText;
                foreach (var attachment in message.Attachments)
                {
                    try
                    {
                        MessageReader.ExtractPart(data, attachment.PartId);
                    }
                    catch (MimeException)
                    {
                        // A part that cannot be extracted is a typed failure.
                    }
                }
            }
        }
    }

    [Fact]
    public void DeeplyNestedMultipartsDoNotOverflowTheStack()
    {
        const int Depth = 300;
        var raw = new StringBuilder("From: a@example.com\r\nSubject: deep\r\nMIME-Version: 1.0\r\n");
        raw.Append("Content-Type: multipart/mixed; boundary=\"b0\"\r\n\r\n");
        for (var level = 0; level < Depth; level++)
        {
            raw.Append(System.Globalization.CultureInfo.InvariantCulture, $"--b{level}\r\nContent-Type: multipart/mixed; boundary=\"b{level + 1}\"\r\n\r\n");
        }

        raw.Append(System.Globalization.CultureInfo.InvariantCulture, $"--b{Depth}\r\nContent-Type: text/plain\r\n\r\ndeep text\r\n");
        for (var level = Depth; level >= 0; level--)
        {
            raw.Append(System.Globalization.CultureInfo.InvariantCulture, $"--b{level}--\r\n");
        }

        // Must not overflow the stack; what passes the depth limit is ignored.
        Assert.Equal("deep", MessageReader.ParseRaw(Bytes(raw.ToString())).Subject);
    }

    [Fact]
    public void HostileHtmlInTheBodyIsReturnedUntouched()
    {
        const string Raw = "From: a@example.com\r\nSubject: x\r\nContent-Type: text/html\r\n\r\n<script>alert(1)</script><img src=x onerror=alert(2)>";
        var message = MessageReader.ParseRaw(Bytes(Raw));
        Assert.Contains("<script>alert(1)</script>", message.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheListIdHeaderIsReadUnfoldedAndAbsentWhenMissing()
    {
        var raw = Bytes("From: lista@example.org\r\nList-Id: Lista de Dev\r\n <dev.example.org>\r\nSubject: oi\r\n\r\ncorpo");
        Assert.Equal("Lista de Dev <dev.example.org>", MessageReader.ParseRaw(raw).Headers.ListId);
        Assert.Null(MessageReader.ParseRaw(Bytes("From: a@example.com\r\n\r\ncorpo")).Headers.ListId);
    }
}
