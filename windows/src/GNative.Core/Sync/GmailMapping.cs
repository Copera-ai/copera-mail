using System.Globalization;
using GNative.Core.Imap;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

/// <summary>Gmail's IMAP view of labels and flags, in the ids the store keeps (system ids, user labels by name).</summary>
internal static class LabelMapping
{
    /// <summary>The system label id of a Gmail IMAP label (<c>\Inbox</c>), or the name itself for a user label. <c>null</c> for backslash names we do not model.</summary>
    public static string? LabelId(string gmailLabel)
    {
        ArgumentNullException.ThrowIfNull(gmailLabel);
        if (!gmailLabel.StartsWith('\\'))
        {
            return gmailLabel;
        }

        return gmailLabel.ToLowerInvariant() switch
        {
            "\\inbox" => SystemLabel.Inbox,
            "\\sent" => SystemLabel.Sent,
            "\\draft" or "\\drafts" => SystemLabel.Draft,
            "\\starred" or "\\flagged" => SystemLabel.Starred,
            "\\important" => SystemLabel.Important,
            "\\trash" => SystemLabel.Trash,
            "\\spam" or "\\junk" => SystemLabel.Spam,
            _ => null,
        };
    }

    /// <summary>The label as <c>X-GM-LABELS</c> writes it. <c>null</c> for ids that are flags or not labels at all (UNREAD, STARRED, SENT, DRAFT, TRASH, SPAM).</summary>
    public static string? GmailLabel(string labelId) => labelId switch
    {
        SystemLabel.Inbox => "\\Inbox",
        SystemLabel.Important => "\\Important",
        SystemLabel.Unread or SystemLabel.Starred or SystemLabel.Sent or SystemLabel.Draft or SystemLabel.Trash or SystemLabel.Spam => null,
        _ => labelId,
    };

    /// <summary>Every label id of a message: its Gmail labels, <c>UNREAD</c> without <c>\Seen</c>, <c>STARRED</c> with <c>\Flagged</c>, <c>DRAFT</c> with <c>\Draft</c>.</summary>
    public static IReadOnlyList<string> LabelIds(IEnumerable<string> labels, IEnumerable<string> flags, IEnumerable<string>? extra = null)
    {
        var ids = labels.Select(LabelId).OfType<string>().Concat(extra ?? []).ToList();
        var lower = flags.Select(flag => flag.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (!lower.Contains("\\seen"))
        {
            ids.Add(SystemLabel.Unread);
        }

        if (lower.Contains("\\flagged"))
        {
            ids.Add(SystemLabel.Starred);
        }

        if (lower.Contains("\\draft"))
        {
            ids.Add(SystemLabel.Draft);
        }

        return [.. ids.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The system labels the store shows for every account (Gmail's own list minus categories and chat).</summary>
    public static IReadOnlyList<(string Id, string Name)> SystemLabels { get; } =
    [
        (SystemLabel.Inbox, "Inbox"),
        (SystemLabel.Starred, "Starred"),
        (SystemLabel.Sent, "Sent"),
        (SystemLabel.Draft, "Drafts"),
        (SystemLabel.Important, "Important"),
        (SystemLabel.Spam, "Spam"),
        (SystemLabel.Trash, "Trash"),
        (SystemLabel.Unread, "Unread"),
    ];
}

/// <summary>The special-use mailboxes of an account, found by their LIST attributes.</summary>
internal sealed record MailboxNames
{
    public string AllMail { get; init; } = "[Gmail]/All Mail";

    public string Trash { get; init; } = "[Gmail]/Trash";

    public string Spam { get; init; } = "[Gmail]/Spam";

    public string Drafts { get; init; } = "[Gmail]/Drafts";

    public string Sent { get; init; } = "[Gmail]/Sent Mail";

    public string Inbox { get; init; } = "INBOX";

    public static MailboxNames From(IEnumerable<ImapListEntry> entries)
    {
        var names = new MailboxNames();
        foreach (var entry in entries)
        {
            names = names with
            {
                AllMail = entry.Has("\\All") ? entry.Name : names.AllMail,
                Trash = entry.Has("\\Trash") ? entry.Name : names.Trash,
                Spam = entry.Has("\\Junk") ? entry.Name : names.Spam,
                Drafts = entry.Has("\\Drafts") ? entry.Name : names.Drafts,
                Sent = entry.Has("\\Sent") ? entry.Name : names.Sent,
            };
        }

        return names;
    }

    /// <summary>The mailbox that holds a label's Trash or Spam messages.</summary>
    public string? Bin(string label) => label switch
    {
        SystemLabel.Trash => Trash,
        SystemLabel.Spam => Spam,
        _ => null,
    };
}

/// <summary>IMAP fetch records into store records.</summary>
internal static class HeaderMapping
{
    /// <summary><c>null</c> for a record that lacks what a message needs (ids, UID).</summary>
    public static MessageHeaderRecord? Record(ImapFetchData data, bool inAllMail, string? binLabel = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Uid is not { } uid || data.GmMsgIdHex is not { } messageId || data.GmThreadIdHex is not { } threadId)
        {
            return null;
        }

        MessageContent content;
        try
        {
            content = data.HeaderFields is { } fields ? MessageReader.ParseRaw(fields) : new MessageContent();
        }
        catch (MimeException)
        {
            content = new MessageContent();
        }

        var headers = content.Headers;
        static EmailAddress Address(Mailbox mailbox) => new(mailbox.Address, mailbox.Name);
        static string Bracketed(string id) => "<" + id + ">";
        return new MessageHeaderRecord
        {
            AllMailUid = inAllMail ? uid : null,
            MessageId = messageId,
            ThreadId = threadId,
            InternalDate = data.InternalDate ?? DateTimeOffset.UnixEpoch,
            SizeEstimate = data.Size ?? 0,
            Subject = headers.Subject ?? string.Empty,
            From = headers.From.Count > 0 ? Address(headers.From[0]) : null,
            To = headers.To.Select(Address).ToValueList(),
            Cc = headers.Cc.Select(Address).ToValueList(),
            ReplyTo = headers.ReplyTo.Select(Address).ToValueList(),
            DateHeader = headers.Date is { } date ? DateTimeOffset.FromUnixTimeSeconds(date.Unix) : null,
            RfcMessageId = headers.MessageId is { } rfc ? Bracketed(rfc) : null,
            InReplyTo = headers.InReplyTo.Count > 0 ? Bracketed(headers.InReplyTo[0]) : null,
            References = headers.References.Select(Bracketed).ToValueList(),
            ListId = headers.ListId,
            Snippet = string.Empty,
            HasAttachments = data.HasAttachments ?? false,
            LabelIds = LabelMapping.LabelIds(data.Labels ?? [], data.Flags ?? [], binLabel is null ? null : [binLabel]).ToValueList(),
        };
    }

    /// <summary>The decimal <c>X-GM-MSGID</c> of a hex message id.</summary>
    public static ulong? DecimalId(string hex) =>
        ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : null;
}
