using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>A file attached to an outgoing message.</summary>
/// <param name="Filename">The file name.</param>
/// <param name="ContentType">The media type.</param>
/// <param name="Data">The bytes.</param>
public sealed record OutgoingAttachment(string Filename, string ContentType, byte[] Data);

/// <summary>An image the HTML references with <c>cid:</c>.</summary>
/// <param name="ContentId">The Content-ID, without brackets.</param>
/// <param name="ContentType">The media type.</param>
/// <param name="Filename">The file name, when there is one.</param>
/// <param name="Data">The bytes.</param>
public sealed record OutgoingInlineImage(string ContentId, string ContentType, string? Filename, byte[] Data)
{
    public OutgoingInlineImage(string contentId, string contentType, byte[] data)
        : this(contentId, contentType, null, data)
    {
    }
}

/// <summary>What the composer produces; <see cref="MessageBuilder"/> turns it into RFC 5322.</summary>
public sealed record OutgoingMessage(Mailbox From)
{
    public IReadOnlyList<Mailbox> To { get; init; } = [];

    public IReadOnlyList<Mailbox> Cc { get; init; } = [];

    public IReadOnlyList<Mailbox> Bcc { get; init; } = [];

    public Mailbox? ReplyTo { get; init; }

    public string Subject { get; init; } = string.Empty;

    public string Html { get; init; } = string.Empty;

    /// <summary>Text alternative; when null it is derived from the HTML.</summary>
    public string? Text { get; init; }

    /// <summary>Message-ID of the message being answered, without brackets.</summary>
    public string? InReplyTo { get; init; }

    public IReadOnlyList<string> References { get; init; } = [];

    public IReadOnlyList<OutgoingAttachment> Attachments { get; init; } = [];

    public IReadOnlyList<OutgoingInlineImage> InlineImages { get; init; } = [];

    /// <summary>Fixed Message-ID (without brackets); generated when null.</summary>
    public string? MessageId { get; init; }

    /// <summary>Fixed Date (Unix seconds); now when null.</summary>
    public long? Date { get; init; }
}

/// <summary>A message built for sending.</summary>
/// <param name="Raw">The RFC 5322 bytes.</param>
/// <param name="MessageId">Message-ID in the header, without brackets.</param>
public sealed record BuiltMessage(byte[] Raw, string MessageId)
{
    /// <summary>The <c>raw</c> field of <c>messages.send</c> and <c>drafts.create</c>.</summary>
    public string Base64Url => MessageReader.EncodeBase64Url(Raw);
}

/// <summary>Builds RFC 5322 messages: multipart/mixed &gt; multipart/alternative &gt; (text/plain, multipart/related &gt; (text/html, images)).</summary>
public static partial class MessageBuilder
{
    private static readonly string[] Weekdays = ["Thu", "Fri", "Sat", "Sun", "Mon", "Tue", "Wed"];
    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <summary>Builds the message; <paramref name="clock"/> supplies "now" when the message has no fixed date.</summary>
    public static BuiltMessage Build(OutgoingMessage message, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var addresses = new List<Mailbox> { message.From };
        addresses.AddRange(message.To);
        addresses.AddRange(message.Cc);
        addresses.AddRange(message.Bcc);
        if (message.ReplyTo is { } replyToBox)
        {
            addresses.Add(replyToBox);
        }

        foreach (var mailbox in addresses)
        {
            mailbox.Validate();
        }

        var messageId = CleanId(message.MessageId) ?? GenerateId(message.From.Domain);
        var unix = message.Date ?? (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
        var boundaries = new Boundaries(messageId);
        var output = new Writer();

        output.Header("MIME-Version", "1.0");
        output.Header("Date", FormatDate(unix));
        output.Header("Message-ID", $"<{messageId}>");
        output.Header("Subject", SubjectValue(message.Subject));
        output.Header("From", AddressList([message.From]));
        if (message.To.Count > 0)
        {
            output.Header("To", AddressList(message.To));
        }

        if (message.Cc.Count > 0)
        {
            output.Header("Cc", AddressList(message.Cc));
        }

        if (message.Bcc.Count > 0)
        {
            output.Header("Bcc", AddressList(message.Bcc));
        }

        if (message.ReplyTo is { } replyTo)
        {
            output.Header("Reply-To", AddressList([replyTo]));
        }

        if (ValidReference(message.InReplyTo) is { } parent)
        {
            output.Header("In-Reply-To", $"<{parent}>");
        }

        var references = message.References.Select(ValidReference).OfType<string>().ToList();
        if (references.Count > 0)
        {
            output.Header("References", string.Join(' ', references.Select(r => $"<{r}>")));
        }

        var text = message.Text ?? HtmlText.ToText(message.Html);
        var alternative = AlternativeBody(message, text, boundaries);
        if (message.Attachments.Count > 0)
        {
            output.Header("Content-Type", $"multipart/mixed; boundary=\"{boundaries.Mixed}\"");
            output.Blank();
            output.Line($"--{boundaries.Mixed}");
            output.Raw(alternative);
            foreach (var attachment in message.Attachments)
            {
                output.Line($"--{boundaries.Mixed}");
                output.Raw(AttachmentPart(attachment));
            }

            output.Line($"--{boundaries.Mixed}--");
        }
        else
        {
            output.Raw(alternative);
        }

        return new BuiltMessage(output.ToArray(), messageId);
    }

    // MARK: - Structure

    private readonly record struct Boundaries(string Alternative, string Related, string Mixed)
    {
        public Boundaries(string seed)
            : this(string.Empty, string.Empty, string.Empty)
        {
            unchecked
            {
                var hash = 0xcbf29ce484222325UL;
                foreach (var b in Encoding.UTF8.GetBytes(seed))
                {
                    hash ^= b;
                    hash *= 0x0000_0100_0000_01b3UL;
                }

                var hex = hash.ToString("x16", CultureInfo.InvariantCulture);
                Alternative = $"=_gn_{hex}_alt";
                Related = $"=_gn_{hex}_rel";
                Mixed = $"=_gn_{hex}_mixed";
            }
        }
    }

    /// <summary>Headers and body of the <c>multipart/alternative</c> part (with its blank line).</summary>
    private static byte[] AlternativeBody(OutgoingMessage message, string text, Boundaries boundaries)
    {
        var output = new Writer();
        output.Header("Content-Type", $"multipart/alternative; boundary=\"{boundaries.Alternative}\"");
        output.Blank();
        output.Line($"--{boundaries.Alternative}");
        output.Raw(TextPart("text/plain", text));
        output.Line($"--{boundaries.Alternative}");
        if (message.InlineImages.Count == 0)
        {
            output.Raw(TextPart("text/html", message.Html));
        }
        else
        {
            output.Header("Content-Type", $"multipart/related; type=\"text/html\"; boundary=\"{boundaries.Related}\"");
            output.Blank();
            output.Line($"--{boundaries.Related}");
            output.Raw(TextPart("text/html", message.Html));
            foreach (var image in message.InlineImages)
            {
                output.Line($"--{boundaries.Related}");
                output.Raw(InlinePart(image));
            }

            output.Line($"--{boundaries.Related}--");
        }

        output.Line($"--{boundaries.Alternative}--");
        return output.ToArray();
    }

    private static byte[] TextPart(string type, string body)
    {
        var output = new Writer();
        var normalized = Crlf(body);
        output.Header("Content-Type", $"{type}; charset=\"utf-8\"");
        if (IsSevenBit(normalized))
        {
            output.Header("Content-Transfer-Encoding", "7bit");
            output.Blank();
            output.Line(normalized);
        }
        else
        {
            output.Header("Content-Transfer-Encoding", "quoted-printable");
            output.Blank();
            output.Line(QuotedPrintable(Encoding.UTF8.GetBytes(normalized)));
        }

        return output.ToArray();
    }

    private static byte[] AttachmentPart(OutgoingAttachment attachment)
    {
        var output = new Writer();
        var type = SanitizeContentType(attachment.ContentType);
        var name = attachment.Filename.Length == 0 ? "attachment" : SingleLine(attachment.Filename);
        output.Header("Content-Type", $"{type};\r\n {Parameter("name", name)}");
        output.Header("Content-Disposition", $"attachment;\r\n {Parameter("filename", name)}");
        if (type == "message/rfc822" && Array.TrueForAll(attachment.Data, b => b < 0x80 && b != 0))
        {
            output.Header("Content-Transfer-Encoding", "7bit");
            output.Blank();
            output.Raw(NormalizeLineBreaks(attachment.Data));
            output.Crlf();
        }
        else
        {
            output.Header("Content-Transfer-Encoding", "base64");
            output.Blank();
            output.Line(Base64Lines(attachment.Data));
        }

        return output.ToArray();
    }

    private static byte[] InlinePart(OutgoingInlineImage image)
    {
        var output = new Writer();
        var type = SanitizeContentType(image.ContentType);
        var identifier = CleanId(image.ContentId) ?? "image";
        var name = image.Filename is { } filename ? SingleLine(filename) : null;
        if (name is { Length: 0 })
        {
            name = null;
        }

        output.Header("Content-Type", name is null ? type : $"{type};\r\n {Parameter("name", name)}");
        output.Header("Content-ID", $"<{identifier}>");
        output.Header("Content-Disposition", name is null ? "inline" : $"inline;\r\n {Parameter("filename", name)}");
        output.Header("X-Attachment-Id", identifier);
        output.Header("Content-Transfer-Encoding", "base64");
        output.Blank();
        output.Line(Base64Lines(image.Data));
        return output.ToArray();
    }

    // MARK: - Header values

    internal static string SingleLine(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control || rune.Value is 0x2028 or 0x2029)
            {
                sb.Append(' ');
            }
            else
            {
                sb.Append(rune.ToString());
            }
        }

        return TextUtil.TrimHorizontal(sb.ToString());
    }

    private static string SubjectValue(string subject) => EncodeText(SingleLine(subject));

    /// <summary>ASCII text goes as is (folded at spaces); anything else, or tokens too long to fold, as encoded words.</summary>
    private static string EncodeText(string text)
    {
        var longToken = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(t => t.Length > 60);
        if (TextUtil.IsAscii(text) && !text.Contains("=?", StringComparison.Ordinal) && !longToken)
        {
            return Fold(text);
        }

        return HeaderCodec.EncodeHeaderText(text);
    }

    /// <summary>Breaks an ASCII value at spaces so no line passes ~76 characters.</summary>
    private static string Fold(string text)
    {
        var lines = new List<string>();
        var current = string.Empty;
        foreach (var word in text.Split(' '))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > 70)
            {
                lines.Add(current);
                current = " " + word;
            }
            else
            {
                current += current.Length == 0 ? word : " " + word;
            }
        }

        lines.Add(current);
        return string.Join("\r\n", lines);
    }

    private static string AddressList(IEnumerable<Mailbox> mailboxes) => string.Join(",\r\n ", mailboxes.Select(AddressText));

    private static string AddressText(Mailbox mailbox)
    {
        var name = mailbox.Name is { } raw ? SingleLine(raw) : string.Empty;
        if (name.Length == 0)
        {
            return mailbox.Address;
        }

        if (TextUtil.IsAscii(name))
        {
            var plain = name.All(c => char.IsAsciiLetterOrDigit(c) || c == ' ' || "!#$%&'*+-/=?^_`{|}~".Contains(c, StringComparison.Ordinal));
            if (plain && !name.Contains("=?", StringComparison.Ordinal))
            {
                return $"{name} <{mailbox.Address}>";
            }

            var escaped = name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
            return $"\"{escaped}\" <{mailbox.Address}>";
        }

        return $"{HeaderCodec.EncodeHeaderText(name)} <{mailbox.Address}>";
    }

    /// <summary><c>name="value"</c> for ASCII, <c>name*=UTF-8''percent</c> (RFC 2231) otherwise.</summary>
    private static string Parameter(string name, string value)
    {
        if (TextUtil.IsAscii(value))
        {
            var escaped = value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
            return $"{name}=\"{escaped}\"";
        }

        var encoded = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if (b < 0x80 && (char.IsAsciiLetterOrDigit((char)b) || b is (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~'))
            {
                encoded.Append((char)b);
            }
            else
            {
                encoded.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return $"{name}*=UTF-8''{encoded}";
    }

    internal static string SanitizeContentType(string type)
    {
        var lowered = TextUtil.TrimHorizontal(type).ToLowerInvariant();
        var parts = lowered.Split('/');
        static bool Token(string part) =>
            part.Length > 0 && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '+' or '_');
        return parts.Length == 2 && Token(parts[0]) && Token(parts[1]) ? lowered : "application/octet-stream";
    }

    /// <summary>A Message-ID or Content-ID without its brackets; null when it is not a plausible id (spaces, controls, empty).</summary>
    internal static string? CleanId(string? id) => ValidReference(id);

    /// <summary>
    /// A reference id (<c>In-Reply-To</c>, <c>References</c>) without its brackets, or null when it is not a plausible id:
    /// those are dropped, not repaired.
    /// </summary>
    internal static string? ValidReference(string? id)
    {
        if (id is null)
        {
            return null;
        }

        var trimmed = id.Trim().Trim('<', '>');
        var bad = false;
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (rune.Value is '<' or '>' || Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control)
            {
                bad = true;
                break;
            }
        }

        return trimmed.Length == 0 || bad ? null : trimmed;
    }

    private static string GenerateId(string? domain)
    {
        var host = string.IsNullOrEmpty(domain) ? "gnative.invalid" : domain;
        return Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)) + "@" + host;
    }

    // MARK: - Date

    internal static string FormatDate(long unix)
    {
        var days = GmailHtml.FloorDivide(unix, 86_400);
        var remainder = (int)(unix - (days * 86_400));
        var civil = HeaderCodec.CivilFromDays(days);
        var weekday = Weekdays[(int)(((days % 7) + 7) % 7)];
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{weekday}, {civil.Day:D2} {Months[civil.Month - 1]} {civil.Year:D4} {remainder / 3_600:D2}:{remainder % 3_600 / 60:D2}:{remainder % 60:D2} +0000");
    }

    // MARK: - Body encodings
}
