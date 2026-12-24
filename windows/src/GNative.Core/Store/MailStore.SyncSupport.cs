using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

/// <summary>Small queries the sync engine needs on top of the base store API.</summary>
public sealed partial class MailStore
{
    /// <summary>Every mailbox page row of the account (the mailboxes the user has opened).</summary>
    public Task<IReadOnlyList<MailboxSyncPage>> GetMailboxPagesAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<MailboxSyncPage>>(
            db => [.. db.Query("SELECT * FROM mailbox_pages WHERE account_id = ? ORDER BY label_id", accountId.Value).Select(
                row => new MailboxSyncPage(accountId, row.String("label_id"), row.StringOrNull("next_page_token"), Date(row.Int64("updated_at"))))],
            cancellationToken);

    /// <summary>
    /// Puts a send back in the queue after an attempt that did not complete. <paramref name="refundAttempt"/> gives back the attempt
    /// <c>BeginAttemptAsync</c> counted (used when the request provably never left the computer: offline).
    /// </summary>
    public Task RequeueSendAsync(
        long id,
        DateTimeOffset sendAt,
        string? error,
        bool uncertain,
        bool refundAttempt,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default) =>
        WriteAsync(
            db => db.Execute(
                """
                UPDATE sends SET state = 'pending', send_at = ?, uncertain = ?, last_error = ?,
                    attempts = CASE WHEN ? THEN MAX(attempts - 1, 0) ELSE attempts END, updated_at = ?
                WHERE id = ? AND state IN ('pending', 'sending', 'failed')
                """,
                Ms(sendAt), uncertain, error, refundAttempt, Ms(now ?? DateTimeOffset.UtcNow), id),
            cancellationToken);

    /// <summary>After a crash: sends left in <c>sending</c> may or may not have left, so they go back to <c>pending</c> marked uncertain.</summary>
    public Task RecoverInterruptedSendsAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("UPDATE sends SET state = 'pending', uncertain = 1 WHERE state = 'sending'"), cancellationToken);

    /// <summary>Drafts the sync still has to push: edited since the last upload, never uploaded, or discarded (remote delete pending).</summary>
    public Task<IReadOnlyList<Draft>> GetDraftsNeedingSyncAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Draft>>(
            db => [.. db.Query(
                "SELECT * FROM drafts WHERE account_id = ? AND (sync_state != 'synced' OR discarded = 1) ORDER BY updated_at, id", accountId.Value).Select(DraftFrom)],
            cancellationToken);

    /// <summary>
    /// Threads with at least one message whose full body is not stored, in the order a prefetch should read them: unread Inbox
    /// threads first, then the rest of the Inbox, then every other mailbox that was loaded; each group newest first. Threads that only
    /// sit in Trash or Spam are left out. A thread that has all its bodies never shows up, so the list is what is still to do.
    /// </summary>
    public Task<IReadOnlyList<string>> GetThreadsMissingBodiesAsync(AccountId accountId, int limit, CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        return ReadAsync<IReadOnlyList<string>>(
            db => db.Strings(
                """
                SELECT t.id FROM threads t
                WHERE t.account_id = ?1
                  AND EXISTS (
                    SELECT 1 FROM messages m WHERE m.thread_pk = t.pk
                      AND NOT EXISTS (SELECT 1 FROM bodies b WHERE b.message_pk = m.pk AND b.format = 'full'))
                  AND NOT EXISTS (
                    SELECT 1 FROM thread_labels l WHERE l.thread_pk = t.pk AND l.label_id IN (?3, ?4))
                ORDER BY
                  CASE
                    WHEN EXISTS (SELECT 1 FROM thread_labels l WHERE l.thread_pk = t.pk AND l.label_id = ?2 AND l.unread_count > 0) THEN 0
                    WHEN EXISTS (SELECT 1 FROM thread_labels l WHERE l.thread_pk = t.pk AND l.label_id = ?2) THEN 1
                    ELSE 2
                  END,
                  t.last_date DESC, t.pk DESC
                LIMIT ?5
                """,
                accountId.Value, SystemLabel.Inbox, SystemLabel.Trash, SystemLabel.Spam, limit),
            cancellationToken);
    }
}
