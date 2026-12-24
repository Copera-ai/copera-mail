using GNative.Core.Mime;
using static GNative.Core.Tests.Mime.Fixtures;

namespace GNative.Core.Tests.Mime;

public class AddressTests
{
    [Fact]
    public void ParseListReadsNamesAndBareAddresses()
    {
        var list = Mailbox.ParseList("Ana Beltr\u00e3o <ana@example.com>, bob@example.org");
        Assert.Equal([new Mailbox("Ana Beltr\u00e3o", "ana@example.com"), new Mailbox("bob@example.org")], list);
    }

    [Fact]
    public void ParseListHandlesQuotesEncodedWordsAndGroups()
    {
        var list = Mailbox.ParseList("\"Doe, Jane\" <jane@example.com>, =?UTF-8?B?Sm9zw6k=?= <jose@example.com>");
        Assert.Equal([new Mailbox("Doe, Jane", "jane@example.com"), new Mailbox("Jos\u00e9", "jose@example.com")], list);
        var group = Mailbox.ParseList("Team: a@example.com, Bob <b@example.com>;, c@example.com");
        Assert.Equal(["a@example.com", "b@example.com", "c@example.com"], group.Select(m => m.Address));
    }

    [Fact]
    public void ParseListIgnoresGarbageAndNewlines()
    {
        Assert.Empty(Mailbox.ParseList(string.Empty));
        Assert.Empty(Mailbox.ParseList("not an address"));
        var list = Mailbox.ParseList("a@example.com,\r\nBcc: evil@example.com\r\n b@example.com");
        // A line break must not create a new header.
        Assert.All(list, m => Assert.True(m.Address != "evil@example.com" || m.Name is null));
        Assert.Contains(list, m => m.Address == "a@example.com");
    }

    [Fact]
    public void ValidateAcceptsNormalAddresses()
    {
        new Mailbox("ana@example.com").Validate();
        new Mailbox("ana+tag@sub.example.com").Validate();
    }

    [Theory]
    [InlineData("")]
    [InlineData("ana")]
    [InlineData("@example.com")]
    [InlineData("ana@")]
    [InlineData("a b@example.com")]
    [InlineData("ana@example.com\r\nBcc: x@y.z")]
    [InlineData("ana@exam@ple.com")]
    [InlineData("<ana@example.com>")]
    [InlineData("ana@example.com,bob@example.com")]
    [InlineData("a;b@example.com")]
    [InlineData("a\"b@example.com")]
    public void ValidateRejectsDangerousAddresses(string bad)
    {
        var error = Assert.Throws<MimeException>(() => new Mailbox(bad).Validate());
        Assert.Equal(MimeErrorKind.InvalidAddress, error.Kind);
        Assert.Equal(bad, error.Detail);
    }

    [Fact]
    public void DisplayQuotesNamesWithSpecials()
    {
        Assert.Equal("Ana <ana@example.com>", new Mailbox("Ana", "ana@example.com").ToString());
        Assert.Equal("\"Doe, Jane\" <jane@example.com>", new Mailbox("Doe, Jane", "jane@example.com").ToString());
        Assert.Equal("ana@example.com", new Mailbox("ana@example.com").ToString());
    }

    [Fact]
    public void Helpers()
    {
        var mailbox = new Mailbox("Ana", "Ana@Example.COM");
        Assert.Equal("example.com", mailbox.Domain);
        Assert.True(mailbox.SameAddress("ana@example.com"));
        Assert.Equal("Ana", mailbox.DisplayName);
        Assert.Equal("x@y.z", new Mailbox("x@y.z").DisplayName);
        Assert.Null(new Mailbox("  ", "x@y.z").Name);
    }
}

public class ContentTests
{
    [Fact]
    public void PlainTextPrefersTextThenHtml()
    {
        var content = new MessageContent();
        Assert.Equal(string.Empty, content.PlainText);
        content = content with { Html = "<div>Hello<br>World</div>" };
        Assert.Equal("Hello\nWorld", content.PlainText);
        content = content with { Text = "From text" };
        Assert.Equal("From text", content.PlainText);
        content = content with { Text = "   " };
        Assert.Equal("Hello\nWorld", content.PlainText);
    }

    [Fact]
    public void InlineImageLookupIgnoresBracketsAndCase()
    {
        var content = new MessageContent
        {
            InlineImages = [new InlineImage("Logo@Example", "image/png", null, 3, "1", ImageData.Embedded([1, 2, 3]))],
        };
        Assert.NotNull(content.FindInlineImage("<logo@example>"));
        Assert.NotNull(content.FindInlineImage("LOGO@EXAMPLE"));
        Assert.Null(content.FindInlineImage("other"));
    }

    [Fact]
    public void SnippetSkipsQuotesAndSignature()
    {
        var content = new MessageContent { Text = "Hello there,\n\nSee you at   noon.\n> quoted line\n-- \nSig" };
        Assert.Equal("Hello there, See you at noon.", content.Snippet());
        Assert.Equal("Hello", content.Snippet(limit: 5));
        Assert.Equal(content.PlainText, content.SearchText);
    }

    [Fact]
    public void AttachmentDisplayHelpers()
    {
        var named = new Attachment("1", "a.png", "image/png", 1, Disposition.Attachment, null, null);
        Assert.Equal("a.png", named.DisplayName);
        Assert.True(named.IsImage);
        var anonymous = new Attachment("2", null, "application/pdf", 1, Disposition.Unspecified, null, null);
        Assert.Equal("attachment.pdf", anonymous.DisplayName);
        Assert.False(anonymous.IsImage);
    }
}

public class TreeTests
{
    private static Part MakePart(string id, string type) => new() { Id = id, ContentType = type };

    private static Part Text(string id, string type, string body)
    {
        var result = MakePart(id, type);
        result.Data = PartData.FromText(body);
        result.Size = System.Text.Encoding.UTF8.GetByteCount(body);
        return result;
    }

    private static Part Container(string type, params Part[] children)
    {
        var result = MakePart(string.Empty, type);
        result.Children.AddRange(children);
        return result;
    }

    private static Part Image(string id, string cid)
    {
        var result = MakePart(id, "image/png");
        result.ContentId = cid;
        result.Size = 3;
        result.Data = PartData.FromBytes([1, 2, 3]);
        return result;
    }

    [Fact]
    public void ChildIdsFollowTheGmailScheme()
    {
        Assert.Equal("0", Part.ChildId(string.Empty, 0));
        Assert.Equal("2", Part.ChildId(string.Empty, 2));
        Assert.Equal("1.0", Part.ChildId("1", 0));
        Assert.Equal("1.2.3", Part.ChildId("1.2", 3));
    }

    [Fact]
    public void SingleTextPart()
    {
        var classified = PartClassifier.Classify(Text(string.Empty, "text/plain", "hello"));
        Assert.Equal("hello", classified.Text);
        Assert.Null(classified.Html);
        Assert.Empty(classified.Attachments);
    }

    [Fact]
    public void AlternativeKeepsBothBodies()
    {
        var classified = PartClassifier.Classify(Container("multipart/alternative", Text("0", "text/plain", "plain"), Text("1", "text/html", "<b>rich</b>")));
        Assert.Equal("plain", classified.Text);
        Assert.Equal("<b>rich</b>", classified.Html);
    }

    [Fact]
    public void AttachmentDispositionKeepsTextOutOfTheBody()
    {
        var notes = Text("1", "text/plain", "notes");
        notes.Disposition = Disposition.Attachment;
        notes.Filename = "notes.txt";
        var classified = PartClassifier.Classify(Container("multipart/mixed", Text("0", "text/plain", "body"), notes));
        Assert.Equal("body", classified.Text);
        var attachment = Assert.Single(classified.Attachments);
        Assert.Equal("notes.txt", attachment.Filename);
        Assert.Equal("1", attachment.PartId);
    }

    [Fact]
    public void NamedTextIsABodyOnlyWhenItIsTheFirstPart()
    {
        var first = Text("0", "text/plain", "first");
        first.Filename = "a.txt";
        var second = Text("1", "text/plain", "second");
        second.Filename = "b.txt";
        var classified = PartClassifier.Classify(Container("multipart/mixed", first, second));
        Assert.Equal("first", classified.Text);
        Assert.Equal("1", Assert.Single(classified.Attachments).PartId);
    }

    [Fact]
    public void SeveralInlineBodiesAreJoined()
    {
        var classified = PartClassifier.Classify(Container(
            "multipart/mixed",
            Text("0", "text/plain", "one"), Text("1", "text/plain", "two"), Text("2", "text/html", "<p>a</p>"), Text("3", "text/html", "<p>b</p>")));
        Assert.Equal("one\n\ntwo", classified.Text);
        Assert.Equal("<p>a</p>\n<p>b</p>", classified.Html);
    }

    [Fact]
    public void ReferencedCidImagesAreInlineAndTheRestAreAttachments()
    {
        var classified = PartClassifier.Classify(Container(
            "multipart/related",
            Text("0", "text/html", "<img src=\"cid:Logo@x\"> <img src=\"cid:missing\">"), Image("1", "logo@x"), Image("2", "unused@x")));
        var inline = Assert.Single(classified.InlineImages);
        Assert.Equal("logo@x", inline.ContentId);
        Assert.Equal(ImageData.Embedded([1, 2, 3]), inline.Data);
        var attachment = Assert.Single(classified.Attachments);
        Assert.Equal("2", attachment.PartId);
        Assert.Equal("unused@x", attachment.ContentId);
    }

    [Fact]
    public void ImagesAreAttachmentsWhenThereIsNoHtml()
    {
        var classified = PartClassifier.Classify(Container("multipart/mixed", Text("0", "text/plain", "see image"), Image("1", "pic@x")));
        Assert.Empty(classified.InlineImages);
        Assert.Single(classified.Attachments);
    }

    [Fact]
    public void RemoteInlineImageKeepsTheAttachmentId()
    {
        var remote = MakePart("1", "image/png");
        remote.ContentId = "pic@x";
        remote.AttachmentId = "ANGjdJ8";
        remote.Size = 90_000;
        var classified = PartClassifier.Classify(Container("multipart/related", Text("0", "text/html", "<img src=\"cid:pic@x\">"), remote));
        Assert.Equal(ImageData.Remote("ANGjdJ8"), classified.InlineImages[0].Data);
    }

    [Fact]
    public void CalendarPartsAreCollectedWithTheirMethod()
    {
        var invite = Text("1", "text/calendar", "BEGIN:VCALENDAR\nEND:VCALENDAR");
        invite.Params = [("method", "request")];
        var classified = PartClassifier.Classify(Container("multipart/alternative", Text("0", "text/plain", "invite"), invite));
        var calendar = Assert.Single(classified.Calendars);
        Assert.Equal("REQUEST", calendar.Method);
        Assert.StartsWith("BEGIN:VCALENDAR", calendar.Text, StringComparison.Ordinal);
        // Inline in the alternative: not an attachment.
        Assert.Empty(classified.Attachments);
    }

    [Fact]
    public void CalendarSentAsAFileIsAlsoAnAttachment()
    {
        var invite = Text("1", "text/calendar", "BEGIN:VCALENDAR\nEND:VCALENDAR");
        invite.Disposition = Disposition.Attachment;
        invite.Filename = "invite.ics";
        var classified = PartClassifier.Classify(Container("multipart/mixed", Text("0", "text/plain", "x"), invite));
        Assert.Single(classified.Calendars);
        Assert.Equal("invite.ics", Assert.Single(classified.Attachments).Filename);
    }

    [Fact]
    public void AmpHtmlIsDropped()
    {
        var classified = PartClassifier.Classify(Container(
            "multipart/alternative",
            Text("0", "text/plain", "p"), Text("1", "text/x-amp-html", "<html amp4email>"), Text("2", "text/html", "<b>h</b>")));
        Assert.Empty(classified.Attachments);
        Assert.Equal("<b>h</b>", classified.Html);
    }

    [Fact]
    public void BodiesWithoutDataStayVisibleAsAttachments()
    {
        var big = MakePart("0", "text/html");
        big.AttachmentId = "ID";
        var classified = PartClassifier.Classify(big);
        Assert.Null(classified.Html);
        Assert.Equal("ID", Assert.Single(classified.Attachments).AttachmentId);
    }

    [Fact]
    public void VeryDeepNestingDoesNotOverflowTheStack()
    {
        var node = Text(string.Empty, "text/plain", "deep");
        for (var i = 0; i < 1_000; i++)
        {
            node = Container("multipart/mixed", node);
        }

        var classified = PartClassifier.Classify(node);
        // Past the limit the core becomes a leaf (not a body): it only must not overflow the stack.
        Assert.Null(classified.Text);
    }
}

public class ParserPieceTests
{
    [Fact]
    public void CleanIdStripsBracketsAndSpaces()
    {
        Assert.Equal("abc@x.y", MessageBuilder.CleanId(" <abc@x.y> "));
        Assert.Equal("abc@x.y", MessageBuilder.CleanId("abc@x.y"));
        Assert.Null(MessageBuilder.CleanId("<>"));
        Assert.Equal(["abc@x.y"], MessageReader.Ids(" <abc@x.y> "));
        Assert.Equal("abc@x.y", RawParser.CleanId(" <abc@x.y> "));
        Assert.Equal(string.Empty, RawParser.CleanId("<>"));
    }

    [Fact]
    public void GarbageIsNotAMessage()
    {
        foreach (var input in new[] { string.Empty, "just some words", "no headers here\r\n\r\nbody here", "X-Only: custom\r\n\r\nbody" })
        {
            var error = Assert.Throws<MimeException>(() => RawParser.Parse(Bytes(input)));
            Assert.Equal(MimeErrorKind.NotAMessage, error.Kind);
        }
    }

    [Fact]
    public void HeadersAreRead()
    {
        var raw = Bytes("From: Ana <ana@example.com>\r\nTo: bob@example.org, Carol <carol@example.net>\r\nCc: dave@example.com\r\n"
            + "Reply-To: replies@example.com\r\nSubject: =?UTF-8?Q?Reuni=C3=A3o?=\r\nDate: Tue, 3 Oct 2023 14:30:00 -0300\r\n"
            + "Message-ID: <m1@example.com>\r\nIn-Reply-To: <m0@example.com>\r\nReferences: <r1@example.com> <m0@example.com>\r\n\r\nbody\r\n");
        var (fields, root) = RawParser.Parse(raw);
        var headers = MessageReader.ParseHeaders(fields);
        Assert.Equal("Reuni\u00e3o", headers.Subject);
        Assert.Equal([new Mailbox("Ana", "ana@example.com")], headers.From);
        Assert.Equal(2, headers.To.Count);
        Assert.Equal([new Mailbox("dave@example.com")], headers.Cc);
        Assert.Equal([new Mailbox("replies@example.com")], headers.ReplyTo);
        Assert.Equal("m1@example.com", headers.MessageId);
        Assert.Equal(["m0@example.com"], headers.InReplyTo);
        Assert.Equal(["r1@example.com", "m0@example.com"], headers.References);
        // 2023-10-03T17:30:00Z.
        Assert.Equal(new MessageDate(1_696_354_200, -180), headers.Date);
        Assert.Equal("text/plain", root.ContentType);
    }

    [Fact]
    public void Base64UrlWithAndWithoutPadding()
    {
        var expected = Bytes("hello?>");
        Assert.Equal(expected, MessageReader.DecodeBase64Url("aGVsbG8_Pg"));
        Assert.Equal(expected, MessageReader.DecodeBase64Url("aGVsbG8_Pg=="));
        Assert.Equal(expected, MessageReader.DecodeBase64Url("aGVsbG8/Pg=="));
        Assert.Equal(expected, MessageReader.DecodeBase64Url("aGVs\r\nbG8_Pg"));
        Assert.Empty(MessageReader.DecodeBase64Url(string.Empty));
        var error = Assert.Throws<MimeException>(() => MessageReader.DecodeBase64Url("!!!"));
        Assert.Equal(MimeErrorKind.InvalidBase64, error.Kind);
        Assert.Equal("aGVsbG8_Pg", MessageReader.EncodeBase64Url(expected));
    }

    [Fact]
    public void TextCharsets()
    {
        Assert.Equal("plain", HeaderCodec.DecodeText(Bytes("plain"), null));
        Assert.Equal("a\u00e7\u00e3o", HeaderCodec.DecodeText(Bytes("a\u00e7\u00e3o"), "utf-8"));
        // ISO-8859-1 declared and really ISO-8859-1 bytes.
        Assert.Equal("a\u00e7\u00e3o", HeaderCodec.DecodeText([0x61, 0xE7, 0xE3, 0x6F], "iso-8859-1"));
        // windows-1252 with curly quotes.
        Assert.Equal("\u201chi\u201d", HeaderCodec.DecodeText([0x93, 0x68, 0x69, 0x94], "windows-1252"));
        // No charset and not UTF-8: windows-1252.
        Assert.Equal("caf\u00e9", HeaderCodec.DecodeText([0x63, 0x61, 0x66, 0xE9], null));
        // Wrong declared charset: the bytes are valid UTF-8.
        Assert.Equal("a\u00e7\u00e3o", HeaderCodec.DecodeText(Bytes("a\u00e7\u00e3o"), "iso-8859-1"));
        // Real Shift_JIS.
        Assert.Equal("\u30cf\u30ed\u30fc", HeaderCodec.DecodeText([0x83, 0x6E, 0x83, 0x8D, 0x81, 0x5B], "shift_jis"));
        // Invalid UTF-8 declared: replaces.
        Assert.Contains('\uFFFD', HeaderCodec.DecodeText([0x61, 0xFF, 0x62], "utf-8"));
        // Unknown charset: does not fail.
        Assert.Equal("abc", HeaderCodec.DecodeText(Bytes("abc"), "x-unknown"));
        // GBK, Big5, EUC-KR, ISO-2022-JP.
        Assert.Equal("\u4f60\u597d", HeaderCodec.DecodeText([0xC4, 0xE3, 0xBA, 0xC3], "gbk"));
        Assert.Equal("\u4f60\u597d", HeaderCodec.DecodeText([0xA7, 0x41, 0xA6, 0x6E], "big5"));
        Assert.Equal("\uc548\ub155", HeaderCodec.DecodeText([0xBE, 0xC8, 0xB3, 0xE7], "euc-kr"));
        Assert.Equal("\u3053\u3093\u306b\u3061\u306f", HeaderCodec.DecodeText(Bytes("\u001B$B$3$s$K$A$O\u001B(B"), "iso-2022-jp"));
    }

    [Fact]
    public void GmailPayloadShape()
    {
        const string Json = """
            {"partId": "", "mimeType": "multipart/mixed", "filename": "",
             "headers": [{"name": "Subject", "value": "Hi"}], "body": {"size": 0},
             "parts": [
               {"partId": "0", "mimeType": "text/plain", "filename": "",
                "headers": [{"name": "Content-Type", "value": "text/plain; charset=\"UTF-8\""}],
                "body": {"size": 5, "data": "aGVsbG8"}},
               {"partId": "1", "mimeType": "application/pdf", "filename": "a.pdf", "body": {"size": 1234, "attachmentId": "ANGjdJ"}}
             ]}
            """;
        var message = MessageReader.ParseFull(Bytes(Json));
        Assert.Equal("Hi", message.Subject);
        Assert.Equal("hello", message.Text);
        var attachment = Assert.Single(message.Attachments);
        Assert.Equal("1", attachment.PartId);
        Assert.Equal("ANGjdJ", attachment.AttachmentId);
        Assert.Equal(1234, attachment.Size);
    }

    [Fact]
    public void MissingFieldsDefault()
    {
        var message = MessageReader.ParseFull(Bytes("{}"));
        Assert.Null(message.Headers.Subject);
        Assert.Null(message.Headers.MessageId);
        Assert.Empty(message.Headers.From);
        Assert.Empty(message.Headers.References);
        Assert.Null(message.Headers.Date);
        Assert.Null(message.Text);
        Assert.Null(message.Html);
    }

    [Fact]
    public void EncodedWordsAndParameters()
    {
        Assert.Equal("a b\u00e9 tail", HeaderCodec.DecodeEncodedWords("=?UTF-8?Q?a_b?= =?UTF-8?B?w6k=?= tail"));
        Assert.Equal("plain =? not encoded", HeaderCodec.DecodeEncodedWords("plain =? not encoded"));
        Assert.Equal("Andr\u00e9", HeaderCodec.DecodeEncodedWords("=?iso-8859-1?Q?Andr=E9?="));
        var continued = HeaderCodec.ParseStructured("attachment; filename*0*=UTF-8''relat%C3%B3rio; filename*1*=%20final.png");
        Assert.Equal("relat\u00f3rio final.png", continued.Param("filename"));
        var plain = HeaderCodec.ParseStructured("text/plain; charset=\"utf-8\"; name=x.txt");
        Assert.Equal("text/plain", plain.Value);
        Assert.Equal("utf-8", plain.Param("charset"));
        Assert.Equal("x.txt", plain.Param("name"));
    }

    [Fact]
    public void Rfc5322Dates()
    {
        Assert.Equal(new MessageDate(1_696_354_200, -180), HeaderCodec.ParseDate("Tue, 3 Oct 2023 14:30:00 -0300"));
        Assert.Equal(new MessageDate(1_696_354_200, 0), HeaderCodec.ParseDate("3 Oct 2023 17:30 GMT"));
        Assert.Equal(1_696_354_200, HeaderCodec.ParseDate("Tue, 03 Oct 23 17:30:00 +0000 (UTC)")?.Unix);
        Assert.Equal(1_696_354_200, HeaderCodec.ParseDate("Tue, 3 Oct 2023 10:30:00 PDT")?.Unix);
        Assert.Null(HeaderCodec.ParseDate("garbage"));
    }

    [Fact]
    public void QuotedPrintableAndTransferEncodings()
    {
        Assert.Equal(Bytes("a\u00e7\u00e3" + "o ="), RawParser.QuotedPrintableDecode(Bytes("a=C3=A7=\r\n=C3=A3o =3D")));
        Assert.Equal(Bytes("hello"), RawParser.Base64Decode(Bytes("aGVs\r\nbG8=")));
        Assert.Equal("a=3Db=20\r\n=C3=A7", MessageBuilder.QuotedPrintable(Bytes("a=b \r\n\u00e7")));
    }
}

public class BuilderPieceTests
{
    [Fact]
    public void CrlfNormalizesEveryStyleOfNewline() =>
        Assert.Equal("a\r\nb\r\nc\r\nd", MessageBuilder.Crlf("a\nb\r\nc\rd"));

    [Fact]
    public void SingleLineRemovesControlCharacters()
    {
        Assert.Equal("Hello  Bcc: evil@example.com", MessageBuilder.SingleLine("Hello\r\nBcc: evil@example.com"));
        Assert.Equal("tab here", MessageBuilder.SingleLine("  tab\there "));
    }

    [Fact]
    public void MessageIdsAreUniqueAndUseTheSenderDomain()
    {
        var message = new OutgoingMessage(new Mailbox("ana@Example.COM")) { Date = 0 };
        var first = MessageBuilder.Build(message).MessageId;
        var second = MessageBuilder.Build(message).MessageId;
        Assert.NotEqual(first, second);
        Assert.EndsWith("@example.com", first, StringComparison.Ordinal);
        Assert.Equal(32, first.Split('@')[0].Length);
    }

    [Fact]
    public void MessageIdCleaning()
    {
        Assert.Equal("abc@x.y", MessageBuilder.CleanId(" <abc@x.y> "));
        Assert.Null(MessageBuilder.CleanId("a b@x.y"));
        Assert.Null(MessageBuilder.CleanId("a\r\nb@x.y"));
        Assert.Null(MessageBuilder.CleanId("<>"));
    }

    [Fact]
    public void ContentTypesAreSanitized()
    {
        Assert.Equal("application/pdf", MessageBuilder.SanitizeContentType("Application/PDF"));
        Assert.Equal("image/svg+xml", MessageBuilder.SanitizeContentType("image/svg+xml"));
        Assert.Equal("application/octet-stream", MessageBuilder.SanitizeContentType("text/plain; charset=x"));
        Assert.Equal("application/octet-stream", MessageBuilder.SanitizeContentType("nonsense"));
        Assert.Equal("application/octet-stream", MessageBuilder.SanitizeContentType("a/b\r\nBcc: x"));
        Assert.Equal("application/octet-stream", MessageBuilder.SanitizeContentType(string.Empty));
    }

    [Fact]
    public void DateHeaderIsRfc5322()
    {
        Assert.Equal("Tue, 03 Oct 2023 17:30:00 +0000", MessageBuilder.FormatDate(1_696_354_200));
        Assert.Equal("Thu, 01 Jan 1970 00:00:00 +0000", MessageBuilder.FormatDate(0));
    }
}
