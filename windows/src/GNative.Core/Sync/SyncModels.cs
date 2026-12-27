using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Sync;

/// <summary>
/// What the sync reports to the UI. Every event carries the account it belongs to (the type makes it impossible to build one
/// without), and none of them selects anything: the UI decides what to show.
/// </summary>
public sealed record SyncEvent(AccountId AccountId, SyncEventKind Kind);

public abstract record SyncEventKind
{
    private SyncEventKind()
    {
    }

    /// <summary>Threads written, changed or removed in the store.</summary>
    public sealed record ThreadsChanged(ValueList<string> ThreadIds) : SyncEventKind;

    public sealed record LabelsChanged : SyncEventKind;

    /// <summary>The exact mailbox counts changed (a STATUS answer, or a local edit adjusted them).</summary>
    public sealed record CountsChanged : SyncEventKind;

    /// <summary>Messages that arrived since the last cycle and are unread in the Inbox (for notifications).</summary>
    public sealed record NewMessages(ValueList<NewMessage> Messages) : SyncEventKind;

    /// <summary>"Syncing {Done} of {Total}".</summary>
    public sealed record Progress(int Done, int Total) : SyncEventKind;

    public sealed record Status(AccountSyncStatus Value) : SyncEventKind;

    /// <summary>An action the user took was refused for good; its local effect has been reverted.</summary>
    public sealed record ActionFailed(long OperationId, OperationKind Kind, string Message) : SyncEventKind;

    public sealed record Send(SendUpdate Update) : SyncEventKind;

    /// <summary>Snoozed threads came back to the Inbox.</summary>
    public sealed record SnoozeWoke(ValueList<string> ThreadIds) : SyncEventKind;

    /// <summary>Sender images were downloaded for these (lowercased) addresses: redraw their avatars.</summary>
    public sealed record AvatarsChanged(ValueList<string> Addresses) : SyncEventKind;
}

public sealed record NewMessage(
    string MessageId,
    string ThreadId,
    string? SenderName,
    string? SenderEmail,
    string Subject,
    string Snippet,
    string BodyText,
    DateTimeOffset ReceivedAt);

public abstract record AccountSyncStatus
{
    private AccountSyncStatus()
    {
    }

    public sealed record Idle(DateTimeOffset? LastSync) : AccountSyncStatus;

    public sealed record Syncing : AccountSyncStatus;

    /// <summary>No connection; the engine keeps trying and the queues wait.</summary>
    public sealed record Offline(DateTimeOffset? LastSync) : AccountSyncStatus;

    /// <summary>The app password was refused: only a new one fixes this.</summary>
    public sealed record LoginExpired : AccountSyncStatus;

    public sealed record Failed(string Message, bool Retryable) : AccountSyncStatus;
}

public abstract record SendPhase
{
    private SendPhase()
    {
    }

    /// <summary>Inside the undo window (or waiting for its scheduled time).</summary>
    public sealed record Pending(DateTimeOffset SendAt) : SendPhase;

    public sealed record Sending : SendPhase;

    /// <summary>The message did not leave (offline) or the server asked to try later; it will go out by itself.</summary>
    public sealed record Waiting(DateTimeOffset RetryAt) : SendPhase;

    public sealed record Sent(string MessageId, string ThreadId, bool Late) : SendPhase;

    public sealed record Failed(string Message, bool Retryable) : SendPhase;

    public sealed record Cancelled : SendPhase;
}

public sealed record SendUpdate(long SendId, string DraftId, SendPhase Phase);

/// <summary>The page a mailbox load fetched.</summary>
public sealed record MailboxPageResult(IReadOnlyList<string> ThreadIds, bool HasMore);

/// <summary>Mailboxes that are not one Gmail label.</summary>
public static class SyntheticMailbox
{
    /// <summary>All Mail: every conversation, whatever its labels.</summary>
    public const string AllMail = "ALL";
}
