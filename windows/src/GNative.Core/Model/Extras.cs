using GNative.Core.Mail;

namespace GNative.Core.Model;

/// <summary>A local signature. Global to the app.</summary>
public sealed record Signature
{
    public Signature(string name, string? id = null, string bodyHtml = "", int position = 0)
    {
        Id = id ?? Guid.NewGuid().ToString("D").ToUpperInvariant();
        Name = name;
        BodyHtml = bodyHtml;
        Position = position;
    }

    public string Id { get; init; }

    public string Name { get; init; }

    public string BodyHtml { get; init; }

    public int Position { get; init; }
}

/// <summary>Which signature applies to a sending address: one for new messages, one for replies.</summary>
public sealed record SignatureAssignment(
    AccountId AccountId,
    string Address,
    string? NewMessageSignatureId = null,
    string? ReplySignatureId = null);

/// <summary>A local message template. Global to the app.</summary>
public sealed record Template
{
    public Template(
        string name,
        string? id = null,
        string? subject = null,
        string bodyHtml = "",
        ValueList<EmailAddress>? to = null,
        ValueList<EmailAddress>? cc = null,
        ValueList<EmailAddress>? bcc = null,
        int position = 0)
    {
        Id = id ?? Guid.NewGuid().ToString("D").ToUpperInvariant();
        Name = name;
        Subject = subject;
        BodyHtml = bodyHtml;
        To = to ?? ValueList<EmailAddress>.Empty;
        Cc = cc ?? ValueList<EmailAddress>.Empty;
        Bcc = bcc ?? ValueList<EmailAddress>.Empty;
        Position = position;
    }

    public string Id { get; init; }

    public string Name { get; init; }

    public string? Subject { get; init; }

    public string BodyHtml { get; init; }

    public ValueList<EmailAddress> To { get; init; }

    public ValueList<EmailAddress> Cc { get; init; }

    public ValueList<EmailAddress> Bcc { get; init; }

    public int Position { get; init; }
}

/// <summary>The thread left the Inbox and comes back at <see cref="Until"/>.</summary>
public sealed record Snooze
{
    public Snooze(
        AccountId accountId,
        string threadId,
        DateTimeOffset until,
        DateTimeOffset? createdAt = null,
        ValueList<string>? restoreLabelIds = null,
        long? operationId = null,
        string? remoteLabelId = null)
    {
        AccountId = accountId;
        ThreadId = threadId;
        Until = until;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        RestoreLabelIds = restoreLabelIds ?? [SystemLabel.Inbox];
        OperationId = operationId;
        RemoteLabelId = remoteLabelId;
    }

    public AccountId AccountId { get; init; }

    public string ThreadId { get; init; }

    public DateTimeOffset Until { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Labels to put back when it wakes up.</summary>
    public ValueList<string> RestoreLabelIds { get; init; }

    /// <summary>The journal entry that archived it: undoing that entry cancels the snooze.</summary>
    public long? OperationId { get; init; }

    /// <summary>Gmail label <c>Copera Mail/Snoozed/&lt;epoch&gt;</c> that carries the time on the server.</summary>
    public string? RemoteLabelId { get; init; }
}

/// <summary>Pin to Top: local metadata, Gmail has no such thing.</summary>
public sealed record Pin
{
    public Pin(AccountId accountId, string threadId, DateTimeOffset? pinnedAt = null)
    {
        AccountId = accountId;
        ThreadId = threadId;
        PinnedAt = pinnedAt ?? DateTimeOffset.UtcNow;
    }

    public AccountId AccountId { get; init; }

    public string ThreadId { get; init; }

    public DateTimeOffset PinnedAt { get; init; }
}

/// <summary>Send Later: the draft goes out at <see cref="SendAt"/>.</summary>
public sealed record ScheduledSend
{
    public ScheduledSend(
        AccountId accountId,
        string draftId,
        DateTimeOffset sendAt,
        DateTimeOffset? createdAt = null,
        long? sendId = null,
        bool isLate = false)
    {
        AccountId = accountId;
        DraftId = draftId;
        SendAt = sendAt;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        SendId = sendId;
        IsLate = isLate;
    }

    public AccountId AccountId { get; init; }

    public string DraftId { get; init; }

    public DateTimeOffset SendAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Outbox entry created when the time came, until it finishes.</summary>
    public long? SendId { get; init; }

    /// <summary>It left long after the scheduled time (the computer was off).</summary>
    public bool IsLate { get; init; }
}
