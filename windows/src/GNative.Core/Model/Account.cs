using GNative.Core.Mail;

namespace GNative.Core.Model;

/// <summary>How an account reaches its mail. Only Gmail over IMAP/SMTP with an app password for now.</summary>
public enum AccountProvider
{
    GmailAppPassword,
}

internal static class AccountProviderWire
{
    public static string Wire(this AccountProvider provider) => provider == AccountProvider.GmailAppPassword ? "gmail_app_password" : "gmail_app_password";

    public static AccountProvider Parse(string? text) => AccountProvider.GmailAppPassword;
}

public sealed record Account
{
    public Account(
        AccountId id,
        string email,
        string name,
        int position = 0,
        DateTimeOffset? createdAt = null,
        AccountProvider provider = AccountProvider.GmailAppPassword)
    {
        Id = id;
        Email = email;
        Name = name;
        Position = position;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        Provider = provider;
    }

    /// <summary>A new account with a freshly generated stable id.</summary>
    public Account(string email, string name, int position = 0, DateTimeOffset? createdAt = null)
        : this(AccountId.Generate(), email, name, position, createdAt)
    {
    }

    public AccountId Id { get; init; }

    public string Email { get; init; }

    public string Name { get; init; }

    public AccountProvider Provider { get; init; }

    /// <summary>Order in the account bar.</summary>
    public int Position { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Per-mailbox IMAP sync cursor. <see cref="Mailbox"/> is the IMAP name (for example <c>INBOX</c> or <c>[Gmail]/All Mail</c>).</summary>
public sealed record MailboxSyncState
{
    public MailboxSyncState(
        AccountId accountId,
        string mailbox,
        uint? uidValidity = null,
        uint? uidNext = null,
        ulong? highestModSeq = null,
        uint? backfillLowUid = null,
        DateTimeOffset? updatedAt = null)
    {
        AccountId = accountId;
        Mailbox = mailbox;
        UidValidity = uidValidity;
        UidNext = uidNext;
        HighestModSeq = highestModSeq;
        BackfillLowUid = backfillLowUid;
        UpdatedAt = updatedAt ?? DateTimeOffset.UtcNow;
    }

    public AccountId AccountId { get; init; }

    public string Mailbox { get; init; }

    public uint? UidValidity { get; init; }

    public uint? UidNext { get; init; }

    public ulong? HighestModSeq { get; init; }

    /// <summary>Lowest UID whose header the backfill has stored; <c>null</c> before the first batch, <c>1</c> (or below) when done.</summary>
    public uint? BackfillLowUid { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}
