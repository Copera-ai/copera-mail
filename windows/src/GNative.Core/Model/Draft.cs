using GNative.Core.Mail;

namespace GNative.Core.Model;

public enum DraftSyncState
{
    LocalOnly,
    Synced,
    Dirty,
}

internal static class DraftSyncStateWire
{
    public static string Wire(this DraftSyncState state) => state switch
    {
        DraftSyncState.Synced => "synced",
        DraftSyncState.Dirty => "dirty",
        _ => "local_only",
    };

    public static DraftSyncState Parse(string? text) => text switch
    {
        "synced" => DraftSyncState.Synced,
        "dirty" => DraftSyncState.Dirty,
        _ => DraftSyncState.LocalOnly,
    };
}

public sealed record Draft
{
    public Draft(
        AccountId accountId,
        string? id = null,
        string? remoteId = null,
        string? messageId = null,
        string? threadId = null,
        string subject = "",
        ValueList<EmailAddress>? to = null,
        ValueList<EmailAddress>? cc = null,
        ValueList<EmailAddress>? bcc = null,
        string bodyHtml = "",
        DraftSyncState syncState = DraftSyncState.LocalOnly,
        bool isDiscarded = false,
        DateTimeOffset? updatedAt = null)
    {
        Id = id ?? Guid.NewGuid().ToString("D").ToUpperInvariant();
        AccountId = accountId;
        RemoteId = remoteId;
        MessageId = messageId;
        ThreadId = threadId;
        Subject = subject;
        To = to ?? ValueList<EmailAddress>.Empty;
        Cc = cc ?? ValueList<EmailAddress>.Empty;
        Bcc = bcc ?? ValueList<EmailAddress>.Empty;
        BodyHtml = bodyHtml;
        SyncState = syncState;
        IsDiscarded = isDiscarded;
        UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>Local id, stable for the UI.</summary>
    public string Id { get; init; }

    public AccountId AccountId { get; init; }

    /// <summary>Gmail draft id, once it exists remotely.</summary>
    public string? RemoteId { get; init; }

    public string? MessageId { get; init; }

    public string? ThreadId { get; init; }

    public string Subject { get; init; }

    public ValueList<EmailAddress> To { get; init; }

    public ValueList<EmailAddress> Cc { get; init; }

    public ValueList<EmailAddress> Bcc { get; init; }

    public string BodyHtml { get; init; }

    public DraftSyncState SyncState { get; init; }

    /// <summary>The user discarded it; the remote delete has not run yet.</summary>
    public bool IsDiscarded { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>
/// The state of a queued send. <c>Pending</c> waits out the undo window; <c>Sending</c> was attempted (maybe with an uncertain
/// result); <c>Failed</c> waits for the user; <c>Sent</c> and <c>Cancelled</c> are final.
/// </summary>
public enum OutboxState
{
    Pending,
    Sending,
    Sent,
    Failed,
    Cancelled,
}

internal static class OutboxStateWire
{
    public static string Wire(this OutboxState state) => state switch
    {
        OutboxState.Sending => "sending",
        OutboxState.Sent => "sent",
        OutboxState.Failed => "failed",
        OutboxState.Cancelled => "cancelled",
        _ => "pending",
    };

    public static OutboxState Parse(string? text) => text switch
    {
        "pending" => OutboxState.Pending,
        "sending" => OutboxState.Sending,
        "sent" => OutboxState.Sent,
        "cancelled" => OutboxState.Cancelled,
        _ => OutboxState.Failed,
    };
}

/// <summary>A queued send.</summary>
public sealed record OutboxSend
{
    public OutboxSend(
        AccountId accountId,
        string draftId,
        string messageIdHeader,
        string token,
        ReadOnlyMemory<byte> mime,
        DateTimeOffset sendAt,
        long id = 0,
        string? threadId = null,
        OutboxState state = OutboxState.Pending,
        int attempts = 0,
        bool isUncertain = false,
        string? lastError = null,
        string? sentMessageId = null,
        string? sentThreadId = null,
        DateTimeOffset? firstAttemptAt = null,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null)
    {
        Id = id;
        AccountId = accountId;
        DraftId = draftId;
        MessageIdHeader = messageIdHeader;
        Token = token;
        Mime = mime;
        ThreadId = threadId;
        State = state;
        Attempts = attempts;
        IsUncertain = isUncertain;
        SendAt = sendAt;
        LastError = lastError;
        SentMessageId = sentMessageId;
        SentThreadId = sentThreadId;
        FirstAttemptAt = firstAttemptAt;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow;
    }

    public long Id { get; init; }

    public AccountId AccountId { get; init; }

    public string DraftId { get; init; }

    public string MessageIdHeader { get; init; }

    /// <summary>Value of the X-Copera-Mail-Send-Id header, to look the message up in Sent after an ambiguous send.</summary>
    public string Token { get; init; }

    public ReadOnlyMemory<byte> Mime { get; init; }

    public string? ThreadId { get; init; }

    public OutboxState State { get; init; }

    public int Attempts { get; init; }

    /// <summary>The last attempt may have reached Gmail: check before retrying.</summary>
    public bool IsUncertain { get; init; }

    public DateTimeOffset SendAt { get; init; }

    public string? LastError { get; init; }

    public string? SentMessageId { get; init; }

    public string? SentThreadId { get; init; }

    public DateTimeOffset? FirstAttemptAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}
