using GNative.Core.Mail;
using GNative.Desktop.Mail;

namespace GNative.Desktop.Services;

/// <summary>An update of the data source: the accounts whose data moved, nothing else (DataSourceUpdate).</summary>
public sealed record DataSourceUpdate(IReadOnlySet<AccountId> ChangedAccounts);

/// <summary>What the user can do to conversations (ThreadAction in UIModels.swift).</summary>
public enum ThreadActionKind
{
    Archive,
    Trash,
    ReportSpam,
    MarkRead,
    MarkUnread,
    Star,
    Unstar,
    Pin,
    Unpin,
    Unsnooze,

    /// <summary>The undo of archive, trash and spam: puts the conversation back in the Inbox.</summary>
    RestoreToInbox,
    Snooze,
}

public sealed record ThreadAction(ThreadActionKind Kind, DateTimeOffset? Until = null)
{
    public static ThreadAction Archive { get; } = new(ThreadActionKind.Archive);

    public static ThreadAction Trash { get; } = new(ThreadActionKind.Trash);

    public static ThreadAction ReportSpam { get; } = new(ThreadActionKind.ReportSpam);

    public static ThreadAction MarkRead { get; } = new(ThreadActionKind.MarkRead);

    public static ThreadAction MarkUnread { get; } = new(ThreadActionKind.MarkUnread);

    public static ThreadAction Star { get; } = new(ThreadActionKind.Star);

    public static ThreadAction Unstar { get; } = new(ThreadActionKind.Unstar);

    public static ThreadAction Pin { get; } = new(ThreadActionKind.Pin);

    public static ThreadAction Unpin { get; } = new(ThreadActionKind.Unpin);

    public static ThreadAction Unsnooze { get; } = new(ThreadActionKind.Unsnooze);

    public static ThreadAction RestoreToInbox { get; } = new(ThreadActionKind.RestoreToInbox);

    public static ThreadAction Snooze(DateTimeOffset until) => new(ThreadActionKind.Snooze, until);
}

/// <summary>What to call to take an action back. Operations undo through the journal; pins flip back.</summary>
public sealed record UndoToken(
    Guid Id,
    IReadOnlyDictionary<AccountId, IReadOnlyList<long>> Operations,
    IReadOnlyList<ThreadKey> Pinned,
    IReadOnlyList<ThreadKey> Unpinned,
    string Message = "");

public enum SyncStatusKind
{
    Synced,
    Syncing,
    Offline,
    Failed,

    /// <summary>Calls are held back: Gmail's rate limit (the time they go again) or a long wait for the quota (no time).</summary>
    Waiting,
}

/// <summary>The sidebar footer: syncing progress, offline, a failure, or the time of the last sync (SyncStatus in UIModels.swift).</summary>
public sealed record SyncStatus(SyncStatusKind Kind, DateTimeOffset? At = null, int Done = 0, int Total = 0, string Message = "")
{
    public static SyncStatus Synced(DateTimeOffset at) => new(SyncStatusKind.Synced, at);

    public static SyncStatus Syncing(int done = 0, int total = 0) => new(SyncStatusKind.Syncing, Done: done, Total: total);

    public static SyncStatus Offline(DateTimeOffset? lastSynced) => new(SyncStatusKind.Offline, lastSynced);

    public static SyncStatus Failed(string message) => new(SyncStatusKind.Failed, Message: message);

    public static SyncStatus Waiting(DateTimeOffset? until) => new(SyncStatusKind.Waiting, until);
}

/// <summary>Unread Inbox threads in total and per account (the taskbar badge, the tray).</summary>
public sealed record UnreadSummary(IReadOnlyDictionary<AccountId, int> PerAccount)
{
    public int Total => PerAccount.Values.Sum();
}

/// <summary>Where the unread total goes: the taskbar button and the tray (the shell reads the rail counts too; this is the services' own hook).</summary>
public interface IBadgeSink
{
    Task UpdateAsync(UnreadSummary summary);
}

public sealed class NoBadge : IBadgeSink
{
    public Task UpdateAsync(UnreadSummary summary) => Task.CompletedTask;
}

/// <summary>Gives a new account its colour and takes it back when the account goes (the AccountColorStore in the app).</summary>
public interface IAccountColors
{
    void Assign(AccountId account);

    void Remove(AccountId account);

    /// <summary>Drops the colours of every account not in <paramref name="accounts"/> (accounts removed while the app was not running).</summary>
    void Retain(IReadOnlyCollection<AccountId> accounts);
}

public sealed class NoAccountColors : IAccountColors
{
    public void Assign(AccountId account)
    {
    }

    public void Remove(AccountId account)
    {
    }

    public void Retain(IReadOnlyCollection<AccountId> accounts)
    {
    }
}

/// <summary>Why a service call could not be done for the account named.</summary>
public enum AppServicesErrorKind
{
    UnknownAccount,

    /// <summary>The sign-in came back for a different address than the account being reconnected.</summary>
    WrongAccount,
    InvalidOrder,

    /// <summary>A "send mail as" entry is not an email address.</summary>
    InvalidAlias,
}

public sealed class AppServicesException : Exception
{
    public AppServicesException(AppServicesErrorKind kind)
        : base(kind.ToString())
    {
        Kind = kind;
    }

    public AppServicesException()
        : this(AppServicesErrorKind.UnknownAccount)
    {
    }

    public AppServicesException(string message)
        : base(message)
    {
    }

    public AppServicesException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AppServicesErrorKind Kind { get; }
}

/// <summary>A sender address an account can write from (its own address first, then Gmail's aliases).</summary>
public sealed record SenderAddress(string Email, string? Name, bool IsAlias);
