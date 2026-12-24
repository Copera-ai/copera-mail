using GNative.Core.Mail;

namespace GNative.Core.Model;

public sealed record Account
{
    public Account(AccountId id, string email, string name, int position = 0, DateTimeOffset? createdAt = null)
    {
        Id = id;
        Email = email;
        Name = name;
        Position = position;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
    }

    /// <summary>A new account with a freshly generated stable id.</summary>
    public Account(string email, string name, int position = 0, DateTimeOffset? createdAt = null)
        : this(AccountId.Generate(), email, name, position, createdAt)
    {
    }

    public AccountId Id { get; init; }

    public string Email { get; init; }

    public string Name { get; init; }

    /// <summary>Order in the account bar.</summary>
    public int Position { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Per-account sync cursor.</summary>
public sealed record SyncState
{
    public SyncState(AccountId accountId, ulong? historyId, DateTimeOffset? updatedAt = null)
    {
        AccountId = accountId;
        HistoryId = historyId;
        UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow;
    }

    public AccountId AccountId { get; init; }

    public ulong? HistoryId { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Where the next page of a mailbox starts (Gmail <c>nextPageToken</c>); a null token means no more pages.</summary>
public sealed record MailboxSyncPage
{
    public MailboxSyncPage(AccountId accountId, string labelId, string? nextPageToken, DateTimeOffset? updatedAt = null)
    {
        AccountId = accountId;
        LabelId = labelId;
        NextPageToken = nextPageToken;
        UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow;
    }

    public AccountId AccountId { get; init; }

    public string LabelId { get; init; }

    public string? NextPageToken { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Cached copy of a Gmail filter. Criteria and action stay opaque JSON owned by the Gmail client.</summary>
public sealed record MailFilter(string Id, AccountId AccountId, string CriteriaJson, string ActionJson);
