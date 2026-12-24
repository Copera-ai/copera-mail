using System.Text;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Search;

namespace GNative.Core.Gmail.Mapping;

/// <summary>Turns a <c>threads.get</c> answer into the domain model the store holds.</summary>
public static class GmailThreadMapper
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static IReadOnlyList<Message> Messages(GmailThread thread, AccountId accountId)
    {
        ArgumentNullException.ThrowIfNull(thread);
        return [.. (thread.Messages ?? []).Select(message => MapMessage(message, accountId, thread.Id))];
    }

    public static Message MapMessage(GmailMessage raw, AccountId accountId, string fallbackThreadId)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var payload = raw.Payload;
        string? Header(string name) => payload?.Header(name);
        var parsedFrom = Header("From") is { } fromHeader ? HeaderParsing.ParseAddresses(fromHeader) : [];
        var from = parsedFrom.Count > 0 ? parsedFrom[0] : null;
        return new Message(
            raw.Id,
            accountId,
            raw.ThreadId ?? fallbackThreadId,
            DateTimeOffset.FromUnixTimeMilliseconds(raw.InternalDate ?? 0),
            historyId: ParseId(raw.HistoryId),
            sizeEstimate: raw.SizeEstimate ?? 0,
            snippet: raw.Snippet ?? string.Empty,
            subject: Header("Subject") ?? string.Empty,
            from: from,
            to: Addresses(Header("To")),
            cc: Addresses(Header("Cc")),
            bcc: Addresses(Header("Bcc")),
            replyTo: Addresses(Header("Reply-To")),
            dateHeader: Header("Date") is { } date ? HeaderParsing.ParseDate(date) : null,
            rfcMessageId: Header("Message-ID") ?? Header("Message-Id"),
            inReplyTo: Header("In-Reply-To"),
            references: Header("References")?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToValueList()
                ?? ValueList<string>.Empty,
            listId: Header("List-Id"),
            labelIds: (raw.LabelIds ?? []).ToValueList(),
            attachments: Attachments(payload).ToValueList());
    }

    /// <summary>The Gmail id (decimal text) as a number; <c>null</c> when absent or not a number.</summary>
    public static ulong? ParseId(string? text) =>
        text is not null && ulong.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Parts with a file name (or an attachment id) are attachments; inline ones carry a Content-ID or an <c>inline</c> disposition.</summary>
    public static IReadOnlyList<Attachment> Attachments(MessagePart? part)
    {
        var found = new List<Attachment>();
        Collect(part, found);
        return found;
    }

    /// <summary>The text/plain parts, decoded as UTF-8, for the body index.</summary>
    public static string PlainText(MessagePart? part)
    {
        if (part is null)
        {
            return string.Empty;
        }

        var pieces = new List<string>();
        if (part.MimeType == "text/plain" && string.IsNullOrEmpty(part.Filename) && Decode(part.Body?.DecodedData) is { } text)
        {
            pieces.Add(text);
        }

        foreach (var child in part.Parts ?? [])
        {
            pieces.Add(PlainText(child));
        }

        return string.Join('\n', pieces.Where(piece => piece.Length > 0));
    }

    /// <summary>The text/html part, or the text/plain one escaped, as the composer wants a draft body.</summary>
    public static string DraftBody(MessagePart? part)
    {
        if (part is null)
        {
            return string.Empty;
        }

        if (part.MimeType == "text/html" && Decode(part.Body?.DecodedData) is { } html)
        {
            return html;
        }

        foreach (var child in part.Parts ?? [])
        {
            var found = DraftBody(child);
            if (found.Length > 0)
            {
                return found;
            }
        }

        if (part.MimeType == "text/plain" && Decode(part.Body?.DecodedData) is { } text)
        {
            var escaped = text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
                .Replace("\n", "<br>", StringComparison.Ordinal);
            return $"<div>{escaped}</div>";
        }

        return string.Empty;
    }

    private static ValueList<EmailAddress> Addresses(string? header) =>
        header is null ? ValueList<EmailAddress>.Empty : HeaderParsing.ParseAddresses(header).ToValueList();

    private static void Collect(MessagePart? part, List<Attachment> found)
    {
        if (part is null)
        {
            return;
        }

        var name = part.Filename ?? string.Empty;
        if ((name.Length > 0 || part.Body?.AttachmentId is not null) && part.PartId is { } partId)
        {
            var contentId = part.Header("Content-ID")?.Trim('<', '>', ' ', '\t');
            var disposition = part.Header("Content-Disposition")?.ToLowerInvariant() ?? string.Empty;
            found.Add(new Attachment(
                partId,
                part.Body?.AttachmentId,
                name,
                part.MimeType ?? "application/octet-stream",
                part.Body?.Size ?? 0,
                contentId,
                disposition.StartsWith("inline", StringComparison.Ordinal)));
        }

        foreach (var child in part.Parts ?? [])
        {
            Collect(child, found);
        }
    }

    private static string? Decode(byte[]? data)
    {
        if (data is null)
        {
            return null;
        }

        try
        {
            return StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
