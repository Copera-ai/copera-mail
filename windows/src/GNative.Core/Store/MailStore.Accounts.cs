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
                INSERT INTO accounts (id, email, name, position, created_at) VALUES (?, ?, ?, ?, ?)
                ON CONFLICT(id) DO UPDATE SET email = excluded.email, name = excluded.name, position = excluded.position
                """,
                account.Id.Value, account.Email, account.Name, account.Position, Ms(account.CreatedAt)),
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
        new(new AccountId(row.String("id")), row.String("email"), row.String("name"), row.Int("position"), Date(row.Int64("created_at")));

    // MARK: Sync state

    public Task SetSyncStateAsync(SyncState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, state.AccountId);
                db.Execute(
                    """
                    INSERT INTO sync_state (account_id, history_id, updated_at) VALUES (?, ?, ?)
                    ON CONFLICT(account_id) DO UPDATE SET history_id = excluded.history_id, updated_at = excluded.updated_at
                    """,
                    state.AccountId.Value, state.HistoryId is { } history ? BitPattern(history) : null, Ms(state.UpdatedAt));
            },
            cancellationToken);
    }

    public Task<SyncState?> GetSyncStateAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne("SELECT * FROM sync_state WHERE account_id = ?", accountId.Value) is { } row
                ? new SyncState(accountId, FromBitPattern(row.Int64OrNull("history_id")), Date(row.Int64("updated_at")))
                : null,
            cancellationToken);

    // MARK: Labels

    /// <summary>Replaces the account's label list with <paramref name="labels"/> (what <c>labels.list</c> returned).</summary>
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
                        INSERT OR REPLACE INTO labels (account_id, id, name, kind, color_background, color_text, list_visibility, message_list_visibility)
                        VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                        """,
                        accountId.Value, label.Id, label.Name, label.Kind.Wire(), label.ColorBackground, label.ColorText,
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

    // MARK: Filters (cache)

    public Task ReplaceFiltersAsync(AccountId accountId, IReadOnlyList<MailFilter> filters, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                db.Execute("DELETE FROM filters WHERE account_id = ?", accountId.Value);
                foreach (var filter in filters)
                {
                    db.Execute(
                        "INSERT OR REPLACE INTO filters (account_id, id, criteria_json, action_json) VALUES (?, ?, ?, ?)",
                        accountId.Value, filter.Id, filter.CriteriaJson, filter.ActionJson);
                }
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<MailFilter>> GetFiltersAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<MailFilter>>(
            db => [.. db.Query("SELECT * FROM filters WHERE account_id = ? ORDER BY id", accountId.Value)
                .Select(row => new MailFilter(row.String("id"), accountId, row.String("criteria_json"), row.String("action_json")))],
            cancellationToken);

    // MARK: Mailbox pages

    public Task SetMailboxPageAsync(MailboxSyncPage page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, page.AccountId);
                db.Execute(
                    """
                    INSERT INTO mailbox_pages (account_id, label_id, next_page_token, updated_at) VALUES (?, ?, ?, ?)
                    ON CONFLICT(account_id, label_id) DO UPDATE SET next_page_token = excluded.next_page_token, updated_at = excluded.updated_at
                    """,
                    page.AccountId.Value, page.LabelId, page.NextPageToken, Ms(page.UpdatedAt));
            },
            cancellationToken);
    }

    public Task<MailboxSyncPage?> GetMailboxPageAsync(AccountId accountId, string labelId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne("SELECT * FROM mailbox_pages WHERE account_id = ? AND label_id = ?", accountId.Value, labelId) is { } row
                ? new MailboxSyncPage(accountId, labelId, row.StringOrNull("next_page_token"), Date(row.Int64("updated_at")))
                : null,
            cancellationToken);
}
