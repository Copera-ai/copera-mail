using GNative.Core.Mail;

namespace GNative.Core.Model;

/// <summary>A conversation as the list shows it: a summary derived from its messages.</summary>
public sealed record MailThread
{
    public MailThread(
        string id,
        AccountId accountId,
        ulong? historyId = null,
        string subject = "",
        string snippet = "",
        DateTimeOffset? firstDate = null,
        DateTimeOffset? lastDate = null,
        int messageCount = 0,
        ValueList<EmailAddress>? participants = null,
        bool hasAttachments = false,
        int unreadCount = 0,
        ValueList<string>? labelIds = null)
    {
        Id = id;
        AccountId = accountId;
        HistoryId = historyId;
        Subject = subject;
        Snippet = snippet;
        FirstDate = firstDate ?? DateTimeOffset.UnixEpoch;
        LastDate = lastDate ?? DateTimeOffset.UnixEpoch;
        MessageCount = messageCount;
        Participants = participants ?? ValueList<EmailAddress>.Empty;
        HasAttachments = hasAttachments;
        UnreadCount = unreadCount;
        LabelIds = labelIds ?? ValueList<string>.Empty;
    }

    public string Id { get; init; }

    public AccountId AccountId { get; init; }

    public ulong? HistoryId { get; init; }

    public string Subject { get; init; }

    public string Snippet { get; init; }

    public DateTimeOffset FirstDate { get; init; }

    public DateTimeOffset LastDate { get; init; }

    public int MessageCount { get; init; }

    public ValueList<EmailAddress> Participants { get; init; }

    public bool HasAttachments { get; init; }

    /// <summary>Messages in the thread that are unread.</summary>
    public int UnreadCount { get; init; }

    /// <summary>Every label carried by at least one message of the thread.</summary>
    public ValueList<string> LabelIds { get; init; }

    public bool IsUnread => UnreadCount > 0;
}

/// <summary>What a mailbox list shows.</summary>
public abstract record StoreMailbox
{
    private StoreMailbox()
    {
    }

    /// <summary>One account's label (Inbox, Sent, a user label...).</summary>
    public static StoreMailbox ForLabel(AccountId account, string labelId) => new LabelBox(account, labelId);

    /// <summary>Every thread of the account, regardless of label ("All Mail" without the Gmail label).</summary>
    public static StoreMailbox AllMail(AccountId account) => new AllMailBox(account);

    /// <summary>The same label across several accounts (unified inbox), newest first.</summary>
    public static StoreMailbox Unified(IEnumerable<AccountId> accounts, string labelId)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return new UnifiedBox(accounts.ToValueList(), labelId);
    }

    public sealed record LabelBox(AccountId Account, string LabelId) : StoreMailbox;

    public sealed record AllMailBox(AccountId Account) : StoreMailbox;

    public sealed record UnifiedBox(ValueList<AccountId> Accounts, string LabelId) : StoreMailbox;
}

/// <summary>Keyset cursor of a mailbox page: the sort key of the last thread already shown.</summary>
public readonly record struct MailboxCursor(DateTimeOffset Date, long RowId);

public sealed record ThreadPage(ValueList<MailThread> Threads, MailboxCursor? NextCursor);

/// <summary>A search result: threads come back ranked by relevance, then by date.</summary>
public readonly record struct SearchHit(AccountId AccountId, string ThreadId, DateTimeOffset Date);
