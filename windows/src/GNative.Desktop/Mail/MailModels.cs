using GNative.Core.Mail;
using GNative.Core.Search;

namespace GNative.Desktop.Mail;

public enum AccountConnection
{
    Normal,
    Syncing,
    Offline,
    SignInExpired,
}

public sealed record RailAccount(AccountId Id, string Name, string Email, int Unread = 0, AccountConnection Connection = AccountConnection.Normal)
{
    public string Initial => Name.Length == 0 ? string.Empty : Name[..1].ToUpperInvariant();
}

/// <summary>Messages carrying the label come from the server's STATUS (<see cref="Messages"/> is null until it has answered).</summary>
public sealed record SidebarLabel(
    AccountId Account,
    string Id,
    string Name,
    string? ColorHex = null,
    int Depth = 0,
    bool IsFavorite = false,
    int Unread = 0,
    int? Messages = null);

public readonly record struct AccountCount(AccountId Account, int Count);

/// <summary>The server's exact size of one mailbox of one account, in messages (IMAP STATUS MESSAGES and UNSEEN).</summary>
public readonly record struct AccountMailboxStats(AccountId Account, int Messages, int Unread);

public sealed record MailboxItem(SystemMailbox Mailbox, IReadOnlyList<AccountCount> Counts)
{
    /// <summary>The exact size of the mailbox per account (the list header); empty until the server has answered.</summary>
    public IReadOnlyList<AccountMailboxStats> Stats { get; init; } = [];

    public int Total => Counts.Sum(count => count.Count);
}

public enum ListFilter
{
    All,
    Unread,
    Starred,
    HasFiles,
}

public enum ListSort
{
    Newest,
    Oldest,
}

public static class ListOptions
{
    public static string Title(this ListFilter filter) => filter switch
    {
        ListFilter.All => "All",
        ListFilter.Unread => "Unread",
        ListFilter.Starred => "Starred",
        ListFilter.HasFiles => "Has files",
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };

    public static string Title(this ListSort sort) => sort == ListSort.Newest ? "Newest" : "Oldest";

    public static string Arrow(this ListSort sort) => sort == ListSort.Newest ? "\u2193" : "\u2191";
}

/// <summary>One row of the thread list (a conversation). Ported from ThreadRow in UIModels.swift.</summary>
public sealed record ThreadRow(ThreadKey Key, string SenderName, string Subject, string Snippet, DateTimeOffset Date)
{
    public int MessageCount { get; init; } = 1;

    public bool HasAttachment { get; init; }

    public bool IsUnread { get; init; }

    public bool IsStarred { get; init; }

    public bool IsPinned { get; init; }

    /// <summary>Sign-in code detected in the message.</summary>
    public string? Code { get; init; }

    public DateTimeOffset? SnoozedUntil { get; init; }

    public DateTimeOffset? ScheduledAt { get; init; }

    public bool IsDraft { get; init; }

    /// <summary>Automatic sender without a logo: neutral avatar icon.</summary>
    public bool IsAutomatic { get; init; }

    /// <summary>The mailbox a search result lives in ("Inbox", "Sent", "All Mail"...); null outside search.</summary>
    public string? MailboxChip { get; init; }

    /// <summary>Up to two initials of the sender name.</summary>
    public string Initials
    {
        get
        {
            var letters = SenderName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => char.IsLetter(word[0]))
                .Take(2)
                .Select(word => char.ToUpperInvariant(word[0]));
            return new string([.. letters]);
        }
    }

    /// <summary>Pinned first, then newest first; ties broken by id so the order is stable.</summary>
    public static int ListOrder(ThreadRow left, ThreadRow right, bool oldestFirst = false)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.IsPinned != right.IsPinned)
        {
            return left.IsPinned ? -1 : 1;
        }

        if (left.Date != right.Date)
        {
            return oldestFirst ? left.Date.CompareTo(right.Date) : right.Date.CompareTo(left.Date);
        }

        var byAccount = string.CompareOrdinal(left.Key.Account.Value, right.Key.Account.Value);
        return byAccount != 0 ? byAccount : string.CompareOrdinal(left.Key.ThreadId, right.Key.ThreadId);
    }
}

public sealed record ThreadQuery(
    AccountScope Scope,
    MailboxSelection Mailbox,
    ListFilter Filter = ListFilter.All,
    ListSort Sort = ListSort.Newest)
{
    /// <summary>What the user typed in the search box; empty is the plain mailbox list.</summary>
    public string Search { get; init; } = string.Empty;

    /// <summary>Where a search starts from: the current mailbox is the Inbox, or everything but Spam and Trash.</summary>
    public SearchMailbox SearchIn { get; init; } = SearchMailbox.AllMail;

    public bool IsSearch => Search.Trim().Length > 0;
}

/// <summary>
/// Where the main window gets its data: the fictitious mailbox (<c>--fixtures</c>) or the store-backed <c>LiveMailSource</c>. Every read is
/// synchronous and answers from memory; a live source refreshes that memory in the background and says so through
/// <see cref="ILiveMailSource.Changed"/>.
/// </summary>
public interface IMailSource
{
    DateTimeOffset Now { get; }

    IReadOnlyList<RailAccount> Accounts();

    IReadOnlyList<MailboxItem> Mailboxes();

    IReadOnlyList<SidebarLabel> Labels(AccountId account);

    IReadOnlyList<ThreadRow> Threads(ThreadQuery query);

    /// <summary>"Mark all as read" over the inboxes of these accounts.</summary>
    void MarkInboxRead(IReadOnlyList<AccountId> accounts);
}
