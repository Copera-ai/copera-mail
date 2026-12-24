using GNative.Core.Mail;

namespace GNative.Core.Model;

public sealed record Attachment
{
    public Attachment(
        string partId,
        string? attachmentId = null,
        string filename = "",
        string mimeType = "application/octet-stream",
        int size = 0,
        string? contentId = null,
        bool isInline = false)
    {
        PartId = partId;
        AttachmentId = attachmentId;
        Filename = filename;
        MimeType = mimeType;
        Size = size;
        ContentId = contentId;
        IsInline = isInline;
    }

    /// <summary>MIME part id inside the message (unique per message).</summary>
    public string PartId { get; init; }

    /// <summary>Gmail attachment id used to download; null for tiny inline parts.</summary>
    public string? AttachmentId { get; init; }

    public string Filename { get; init; }

    public string MimeType { get; init; }

    public int Size { get; init; }

    public string? ContentId { get; init; }

    public bool IsInline { get; init; }
}

public sealed record Message
{
    public Message(
        string id,
        AccountId accountId,
        string threadId,
        DateTimeOffset internalDate,
        ulong? historyId = null,
        int sizeEstimate = 0,
        string snippet = "",
        string subject = "",
        EmailAddress? from = null,
        ValueList<EmailAddress>? to = null,
        ValueList<EmailAddress>? cc = null,
        ValueList<EmailAddress>? bcc = null,
        ValueList<EmailAddress>? replyTo = null,
        DateTimeOffset? dateHeader = null,
        string? rfcMessageId = null,
        string? inReplyTo = null,
        ValueList<string>? references = null,
        string? listId = null,
        ValueList<string>? labelIds = null,
        ValueList<Attachment>? attachments = null)
    {
        Id = id;
        AccountId = accountId;
        ThreadId = threadId;
        InternalDate = internalDate;
        HistoryId = historyId;
        SizeEstimate = sizeEstimate;
        Snippet = snippet;
        Subject = subject;
        From = from;
        To = to ?? ValueList<EmailAddress>.Empty;
        Cc = cc ?? ValueList<EmailAddress>.Empty;
        Bcc = bcc ?? ValueList<EmailAddress>.Empty;
        ReplyTo = replyTo ?? ValueList<EmailAddress>.Empty;
        DateHeader = dateHeader;
        RfcMessageId = rfcMessageId;
        InReplyTo = inReplyTo;
        References = references ?? ValueList<string>.Empty;
        ListId = listId;
        LabelIds = labelIds ?? ValueList<string>.Empty;
        Attachments = attachments ?? ValueList<Attachment>.Empty;
    }

    public string Id { get; init; }

    public AccountId AccountId { get; init; }

    public string ThreadId { get; init; }

    public DateTimeOffset InternalDate { get; init; }

    public ulong? HistoryId { get; init; }

    public int SizeEstimate { get; init; }

    public string Snippet { get; init; }

    public string Subject { get; init; }

    public EmailAddress? From { get; init; }

    public ValueList<EmailAddress> To { get; init; }

    public ValueList<EmailAddress> Cc { get; init; }

    public ValueList<EmailAddress> Bcc { get; init; }

    public ValueList<EmailAddress> ReplyTo { get; init; }

    public DateTimeOffset? DateHeader { get; init; }

    public string? RfcMessageId { get; init; }

    public string? InReplyTo { get; init; }

    public ValueList<string> References { get; init; }

    public string? ListId { get; init; }

    public ValueList<string> LabelIds { get; init; }

    public ValueList<Attachment> Attachments { get; init; }

    public bool IsUnread => LabelIds.Contains(SystemLabel.Unread);
}

/// <summary>Which representation of a message body is cached.</summary>
public enum BodyFormat
{
    Full,
    Raw,
}

internal static class BodyFormatWire
{
    public static string Wire(this BodyFormat format) => format == BodyFormat.Raw ? "raw" : "full";
}
