using System.Text;
using System.Text.Json;

namespace GNative.Core.Mime;

/// <summary>Entry points for reading messages: Gmail's <c>raw</c> format (RFC 5322 bytes) and <c>full</c> format (JSON payload).</summary>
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

    /// <summary>Reads the <c>raw</c> field of the Gmail API (base64url, padding optional).</summary>
    public static MessageContent ParseRawBase64Url(string text) => ParseRaw(DecodeBase64Url(text));

    /// <summary>The bytes of one part (transfer encoding undone, charset intact). <c>message/rfc822</c> returns the nested message.</summary>
    public static byte[] ExtractPart(byte[] raw, string partId)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(partId);
        return RawParser.Extract(raw, partId);
    }

    /// <summary>Tolerant base64url: padding optional, <c>+/</c> accepted, whitespace ignored.</summary>
    public static byte[] DecodeBase64Url(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var allowed = new List<byte>(text.Length);
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            if (b is 0x20 or 0x0A or 0x0D or 0x09)
            {
                continue;
            }

            var valid = b is (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A) or (>= 0x30 and <= 0x39) or 0x2B or 0x2F or 0x2D or 0x5F or 0x3D;
            if (!valid)
            {
                throw new MimeException(MimeErrorKind.InvalidBase64);
            }

            allowed.Add(b);
        }

        return RawParser.Base64Decode(allowed.ToArray());
    }

    /// <summary>Encodes for the Gmail API (<c>raw</c> of <c>messages.send</c>): base64url without padding.</summary>
    public static string EncodeBase64Url(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').Replace("=", string.Empty, StringComparison.Ordinal);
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

    // MARK: - Gmail "full" format

    /// <summary>Reads Gmail's <c>full</c> format: the message object (with <c>payload</c>) or just the payload, as JSON.</summary>
    public static MessageContent ParseFull(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 512 });
        }
        catch (JsonException)
        {
            throw new MimeException(MimeErrorKind.InvalidPayload, "not JSON");
        }

        using (document)
        {
            var element = document.RootElement;
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new MimeException(MimeErrorKind.InvalidPayload, "not an object");
            }

            if (element.TryGetProperty("payload", out var payloadElement) && payloadElement.ValueKind == JsonValueKind.Object)
            {
                element = payloadElement;
            }

            return ParseFull(GmailPayload.Read(element));
        }
    }

    internal static MessageContent ParseFull(GmailPayload payload)
    {
        var fields = new HeaderFields();
        foreach (var header in payload.Headers ?? [])
        {
            var bad = header.Name.Length == 0 || header.Name.AsSpan().IndexOfAny(":\r\n") >= 0;
            if (!bad)
            {
                fields.Fields.Add((header.Name, header.Value));
            }
        }

        var root = ConvertPart(payload, string.Empty, 0);
        return Build(ParseHeaders(fields), root);
    }

    private static Part ConvertPart(GmailPayload payload, string id, int depth)
    {
        var part = new Part { Id = id };
        var own = new HeaderFields();
        foreach (var header in payload.Headers ?? [])
        {
            if (header.Name.Length > 0)
            {
                own.Fields.Add((header.Name, header.Value));
            }
        }

        var typeHeader = own.First("Content-Type") is { } typeText ? HeaderCodec.ParseStructured(typeText) : null;
        if (typeHeader is not null && typeHeader.Value.Length > 0)
        {
            part.ContentType = typeHeader.Value;
            part.Params = typeHeader.Params;
        }
        else if (!string.IsNullOrEmpty(payload.MimeType))
        {
            part.ContentType = payload.MimeType.ToLowerInvariant();
        }
        else
        {
            part.ContentType = "application/octet-stream";
        }

        var disposition = own.First("Content-Disposition") is { } dispositionText ? HeaderCodec.ParseStructured(dispositionText) : null;
        part.Disposition = disposition?.Value switch
        {
            "attachment" => Disposition.Attachment,
            "inline" => Disposition.Inline,
            _ => Disposition.Unspecified,
        };
        var name = !string.IsNullOrEmpty(payload.Filename) ? payload.Filename : (disposition?.Param("filename") ?? typeHeader?.Param("name"));
        part.Filename = string.IsNullOrEmpty(name) ? null : name;
        var cid = own.First("Content-ID") is { } cidText ? RawParser.CleanId(cidText) : null;
        part.ContentId = string.IsNullOrEmpty(cid) ? null : cid;
        part.AttachmentId = payload.Body?.AttachmentId;

        if (part.IsMultipart && depth < Part.MaxDepth && payload.Parts is { } children)
        {
            for (var index = 0; index < children.Count; index++)
            {
                var child = children[index];
                part.Children.Add(ConvertPart(child, child.PartId ?? Part.ChildId(id, index), depth + 1));
            }

            return part;
        }

        // Gmail already undid the transfer encoding of the body data, so there is nothing to decode here.
        byte[]? bytes = null;
        if (payload.Body?.Data is { Length: > 0 } data)
        {
            bytes = DecodeBase64Url(data);
        }

        var declared = payload.Body?.Size ?? 0;
        part.Size = declared > 0 ? declared : (bytes?.Length ?? 0);
        if (bytes is not null)
        {
            part.Data = part.MainType == "text"
                ? PartData.FromText(HeaderCodec.DecodeText(bytes, part.Param("charset")))
                : PartData.FromBytes(bytes);
        }

        return part;
    }
}

/// <summary><c>users.messages.get?format=full</c> payload.</summary>
internal sealed class GmailPayload
{
    public string? PartId { get; private set; }

    public string? MimeType { get; private set; }

    public string? Filename { get; private set; }

    public List<GmailHeader>? Headers { get; private set; }

    public GmailBody? Body { get; private set; }

    public List<GmailPayload>? Parts { get; private set; }

    /// <summary>Reads the payload; any field of the wrong type is an invalid payload.</summary>
    public static GmailPayload Read(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Shape();
        }

        var payload = new GmailPayload
        {
            PartId = OptionalString(element, "partId"),
            MimeType = OptionalString(element, "mimeType"),
            Filename = OptionalString(element, "filename"),
        };
        if (Optional(element, "headers") is { } headers)
        {
            if (headers.ValueKind != JsonValueKind.Array)
            {
                throw Shape();
            }

            payload.Headers = [];
            foreach (var item in headers.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw Shape();
                }

                payload.Headers.Add(new GmailHeader(RequiredString(item, "name"), RequiredString(item, "value")));
            }
        }

        if (Optional(element, "body") is { } body)
        {
            if (body.ValueKind != JsonValueKind.Object)
            {
                throw Shape();
            }

            int? size = null;
            if (Optional(body, "size") is { } sizeElement)
            {
                if (sizeElement.ValueKind != JsonValueKind.Number || !sizeElement.TryGetInt32(out var value))
                {
                    throw Shape();
                }

                size = value;
            }

            payload.Body = new GmailBody(size, OptionalString(body, "data"), OptionalString(body, "attachmentId"));
        }

        if (Optional(element, "parts") is { } parts)
        {
            if (parts.ValueKind != JsonValueKind.Array)
            {
                throw Shape();
            }

            payload.Parts = [];
            foreach (var item in parts.EnumerateArray())
            {
                payload.Parts.Add(Read(item));
            }
        }

        return payload;
    }

    private static MimeException Shape() => new(MimeErrorKind.InvalidPayload, "unexpected shape");

    private static JsonElement? Optional(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string? OptionalString(JsonElement element, string name)
    {
        if (Optional(element, name) is not { } value)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : throw Shape();
    }

    private static string RequiredString(JsonElement element, string name) =>
        OptionalString(element, name) ?? throw Shape();
}

internal sealed record GmailHeader(string Name, string Value);

internal sealed record GmailBody(int? Size, string? Data, string? AttachmentId);
