using GNative.Core.Mail;

namespace GNative.Core.Model;

/// <summary>What a journal entry does. Open set: the sync layer decides how to replay each kind remotely.</summary>
public readonly record struct OperationKind(string RawValue)
{
    public static OperationKind Archive { get; } = new("archive");

    public static OperationKind Trash { get; } = new("trash");

    public static OperationKind Spam { get; } = new("spam");

    public static OperationKind MarkRead { get; } = new("mark_read");

    public static OperationKind MarkUnread { get; } = new("mark_unread");

    public static OperationKind Star { get; } = new("star");

    public static OperationKind Unstar { get; } = new("unstar");

    public static OperationKind Move { get; } = new("move");

    public static OperationKind Label { get; } = new("label");

    public static OperationKind Snooze { get; } = new("snooze");

    public override string ToString() => RawValue;
}

/// <summary>Label delta of one message.</summary>
public sealed record OperationChange
{
    public OperationChange(string messageId, ValueList<string>? add = null, ValueList<string>? remove = null)
    {
        MessageId = messageId;
        Add = add ?? ValueList<string>.Empty;
        Remove = remove ?? ValueList<string>.Empty;
    }

    public string MessageId { get; init; }

    public ValueList<string> Add { get; init; }

    public ValueList<string> Remove { get; init; }

    public bool IsEmpty => Add.Count == 0 && Remove.Count == 0;

    /// <summary>The delta that undoes this one.</summary>
    public OperationChange Inverted => new(MessageId, Remove, Add);
}

public enum OperationStatus
{
    Pending,
    InFlight,
    Applied,
    Reverted,
    Cancelled,
}

internal static class OperationStatusWire
{
    public static string Wire(this OperationStatus status) => status switch
    {
        OperationStatus.InFlight => "in_flight",
        OperationStatus.Applied => "applied",
        OperationStatus.Reverted => "reverted",
        OperationStatus.Cancelled => "cancelled",
        _ => "pending",
    };

    public static OperationStatus Parse(string? text) => text switch
    {
        "in_flight" => OperationStatus.InFlight,
        "applied" => OperationStatus.Applied,
        "reverted" => OperationStatus.Reverted,
        "cancelled" => OperationStatus.Cancelled,
        _ => OperationStatus.Pending,
    };
}

/// <summary>A durable journal entry: applied to the local store at once, replayed to Gmail later, undoable.</summary>
public sealed record MailOperation
{
    public MailOperation(
        long id,
        AccountId accountId,
        OperationKind kind,
        ValueList<OperationChange> changes,
        OperationStatus status = OperationStatus.Pending,
        int attempts = 0,
        string? lastError = null,
        long? inverseOf = null,
        bool isUndone = false,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null)
    {
        Id = id;
        AccountId = accountId;
        Kind = kind;
        Changes = changes;
        Status = status;
        Attempts = attempts;
        LastError = lastError;
        InverseOf = inverseOf;
        IsUndone = isUndone;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow;
    }

    public long Id { get; init; }

    public AccountId AccountId { get; init; }

    public OperationKind Kind { get; init; }

    /// <summary>The deltas that actually changed local state (what makes the inverse exact).</summary>
    public ValueList<OperationChange> Changes { get; init; }

    public OperationStatus Status { get; init; }

    public int Attempts { get; init; }

    public string? LastError { get; init; }

    /// <summary>The entry this one reverses.</summary>
    public long? InverseOf { get; init; }

    /// <summary>Already undone by the user.</summary>
    public bool IsUndone { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}
