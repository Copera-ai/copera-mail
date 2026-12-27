using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    // MARK: Accounts

    /// <summary>Inserts or updates an account (matched by its stable id).</summary>
    public Task SaveAccountAsync(Account account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        return WriteAsync(
            db => db.Execute(
                """
                INSERT INTO accounts (id, email, name, provider, position, created_at) VALUES (?, ?, ?, ?, ?, ?)
                ON CONFLICT(id) DO UPDATE SET email = excluded.email, name = excluded.name, provider = excluded.provider,
                    position = excluded.position
                """,
                account.Id.Value, account.Email, account.Name, account.Provider.Wire(), account.Position, Ms(account.CreatedAt)),
            cancellationToken);
    }

    public Task<IReadOnlyList<Account>> GetAccountsAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(FetchAccounts, cancellationToken);

    public Task<Account?> GetAccountAsync(AccountId id, CancellationToken cancellationToken = default) =>
        ReadAsync(db => db.QueryOne("SELECT * FROM accounts WHERE id = ?", id.Value) is { } row ? AccountFrom(row) : null, cancellationToken);

    /// <summary>
    /// Deletes the account and everything that belongs to it (mail, bodies, drafts, journal...) in one transaction, then unlinks the
    /// cached blob files.
    /// </summary>
    public async Task RemoveAccountAsync(AccountId id, CancellationToken cancellationToken = default)
    {
        await WriteAsync(db => db.Execute("DELETE FROM accounts WHERE id = ?", id.Value), cancellationToken).ConfigureAwait(false);
        await PurgeBlobTrashAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static IReadOnlyList<Account> FetchAccounts(Db db) =>
        [.. db.Query("SELECT * FROM accounts ORDER BY position, created_at, id").Select(AccountFrom)];

    private static Account AccountFrom(Row row) =>
        new(
            new AccountId(row.String("id")),
            row.String("email"),
            row.String("name"),
            row.Int("position"),
            Date(row.Int64("created_at")),
            AccountProviderWire.Parse(row.StringOrNull("provider")));

    // MARK: Mailbox sync state

    public Task SetMailboxSyncStateAsync(MailboxSyncState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, state.AccountId);
                db.Execute(
                    """
                    INSERT INTO mailbox_sync_state (account_id, mailbox, uidvalidity, uidnext, highestmodseq, backfill_low_uid, updated_at)
                    VALUES (?, ?, ?, ?, ?, ?, ?)
                    ON CONFLICT(account_id, mailbox) DO UPDATE SET uidvalidity = excluded.uidvalidity, uidnext = excluded.uidnext,
                        highestmodseq = excluded.highestmodseq, backfill_low_uid = excluded.backfill_low_uid, updated_at = excluded.updated_at
                    """,
                    state.AccountId.Value, state.Mailbox, (long?)state.UidValidity, (long?)state.UidNext,
                    state.HighestModSeq is { } modSeq ? BitPattern(modSeq) : null, (long?)state.BackfillLowUid, Ms(state.UpdatedAt));
            },
            cancellationToken);
    }

    public Task<MailboxSyncState?> GetMailboxSyncStateAsync(AccountId accountId, string mailbox, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne("SELECT * FROM mailbox_sync_state WHERE account_id = ? AND mailbox = ?", accountId.Value, mailbox) is { } row
                ? MailboxSyncStateFrom(row, accountId)
                : null,
            cancellationToken);

    public Task<IReadOnlyList<MailboxSyncState>> GetMailboxSyncStatesAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<MailboxSyncState>>(
            db => [.. db.Query("SELECT * FROM mailbox_sync_state WHERE account_id = ? ORDER BY mailbox", accountId.Value)
                .Select(row => MailboxSyncStateFrom(row, accountId))],
            cancellationToken);

    /// <summary>Forgets a mailbox's cursor (UIDVALIDITY changed: the mailbox is synced again from scratch).</summary>
    public Task RemoveMailboxSyncStateAsync(AccountId accountId, string mailbox, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db => db.Execute("DELETE FROM mailbox_sync_state WHERE account_id = ? AND mailbox = ?", accountId.Value, mailbox),
            cancellationToken);

    private static MailboxSyncState MailboxSyncStateFrom(Row row, AccountId accountId) =>
        new(
            accountId,
            row.String("mailbox"),
            (uint?)row.Int64OrNull("uidvalidity"),
            (uint?)row.Int64OrNull("uidnext"),
            FromBitPattern(row.Int64OrNull("highestmodseq")),
            (uint?)row.Int64OrNull("backfill_low_uid"),
            Date(row.Int64("updated_at")));

    // MARK: Labels

    /// <summary>Replaces the account's label list with <paramref name="labels"/> (what the IMAP LIST returned: system roles plus user labels by name).</summary>
    public Task ReplaceLabelsAsync(AccountId accountId, IReadOnlyList<Label> labels, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(labels);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                db.Execute("DELETE FROM labels WHERE account_id = ?", accountId.Value);
                foreach (var label in labels)
                {
                    db.Execute(
                        """
                        INSERT OR REPLACE INTO labels
                            (account_id, id, name, kind, system_role, color_background, color_text, list_visibility, message_list_visibility)
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                        """,
                        accountId.Value, label.Id, label.Name, label.Kind.Wire(),
                        label.Kind == LabelKind.System ? SystemRole(label.Id) : null, label.ColorBackground, label.ColorText,
                        label.ListVisibility.Wire(), label.MessageListVisibility.Wire());
                }
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<Label>> GetLabelsAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync(db => FetchLabels(db, accountId), cancellationToken);

    internal static IReadOnlyList<Label> FetchLabels(Db db, AccountId accountId) =>
        [
            .. db.Query("SELECT * FROM labels WHERE account_id = ? ORDER BY kind DESC, name COLLATE NOCASE", accountId.Value).Select(row => new Label(
                row.String("id"),
                accountId,
                row.String("name"),
                LabelWire.ParseKind(row.String("kind")),
                row.StringOrNull("color_background"),
                row.StringOrNull("color_text"),
                LabelWire.ParseListVisibility(row.String("list_visibility")),
                LabelWire.ParseMessageListVisibility(row.String("message_list_visibility")))),
        ];

    /// <summary>The IMAP special-use role of a system label id (<c>null</c> for ids that have none, such as UNREAD).</summary>
    internal static string? SystemRole(string id) => id switch
    {
        SystemLabel.Inbox => "inbox",
        SystemLabel.Sent => "sent",
        SystemLabel.Draft => "drafts",
        SystemLabel.Trash => "trash",
        SystemLabel.Spam => "spam",
        SystemLabel.Starred => "starred",
        SystemLabel.Important => "important",
        "ALL" => "all",
        _ => null,
    };
}
