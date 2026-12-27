namespace GNative.Core.Mime;

/// <summary>Entry points for reading messages (RFC 5322 bytes).</summary>
public static class MessageReader
{
    /// <summary>Reads RFC 5322 bytes.</summary>
    public static MessageContent ParseRaw(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Length == 0)
        {
            throw new MimeException(MimeErrorKind.NotAMessage);
        }

        var (headers, root) = RawParser.Parse(raw);
        return Build(ParseHeaders(headers), root);
    }

    /// <summary>The bytes of one part (transfer encoding undone, charset intact). <c>message/rfc822</c> returns the nested message.</summary>
    public static byte[] ExtractPart(byte[] raw, string partId)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(partId);
        return RawParser.Extract(raw, partId);
    }

    internal static MessageContent Build(MessageHeaders headers, Part root)
    {
        var classified = PartClassifier.Classify(root);
        return new MessageContent
        {
            Headers = headers,
            Text = classified.Text,
            Html = classified.Html,
            InlineImages = classified.InlineImages,
            Attachments = classified.Attachments,
            Calendars = classified.Calendars,
        };
    }

    // MARK: - Headers

    internal static MessageHeaders ParseHeaders(HeaderFields fields)
    {
        string? Collapsed(string name) =>
            fields.First(name) is { } value ? HeaderCodec.CollapseWhitespace(HeaderCodec.Unfold(value)) : null;

        return new MessageHeaders
        {
            MessageId = fields.First("Message-ID") is { } id ? Ids(id).FirstOrDefault() : null,
            InReplyTo = fields.First("In-Reply-To") is { } reply ? Ids(reply) : [],
            References = fields.All("References").SelectMany(Ids).ToList(),
            Subject = fields.First("Subject") is { } subject
                ? HeaderCodec.CollapseWhitespace(HeaderCodec.DecodeEncodedWords(HeaderCodec.Unfold(subject)))
                : null,
            From = Mailboxes(fields, "From"),
            Sender = Mailboxes(fields, "Sender"),
            ReplyTo = Mailboxes(fields, "Reply-To"),
            To = Mailboxes(fields, "To"),
            Cc = Mailboxes(fields, "Cc"),
            Bcc = Mailboxes(fields, "Bcc"),
            Date = fields.First("Date") is { } date ? HeaderCodec.ParseDate(HeaderCodec.Unfold(date)) : null,
            ListId = Collapsed("List-Id"),
            ListUnsubscribe = Collapsed("List-Unsubscribe"),
            ListUnsubscribePost = Collapsed("List-Unsubscribe-Post"),
        };
    }

    private static List<Mailbox> Mailboxes(HeaderFields fields, string name) =>
        fields.All(name).SelectMany(v => Mailbox.ParseList(HeaderCodec.Unfold(v))).ToList();

    /// <summary>Message ids in <c>&lt;a@b&gt; &lt;c@d&gt;</c> (brackets removed).</summary>
    internal static List<string> Ids(string value)
    {
        var output = new List<string>();
        var position = 0;
        while (true)
        {
            var open = value.IndexOf('<', position);
            if (open < 0)
            {
                break;
            }

            var close = value.IndexOf('>', open);
            if (close < 0)
            {
                break;
            }

            var id = TextUtil.TrimHorizontal(value[(open + 1)..close]);
            if (id.Length > 0)
            {
                output.Add(id);
            }

            position = close + 1;
        }

        if (output.Count == 0)
        {
            output = TextUtil.SplitWhere(value, c => c is ' ' or '\t' or ',').Where(t => t.Contains('@', StringComparison.Ordinal)).ToList();
        }

        return output;
    }
}
