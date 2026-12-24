using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    // MARK: Drafts

    public Task SaveDraftAsync(Draft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, draft.AccountId);
                db.Execute(
                    """
                    INSERT INTO drafts (account_id, id, remote_id, message_id, thread_id, subject, to_json, cc_json, bcc_json,
                        body_html, sync_state, discarded, updated_at)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                    ON CONFLICT(account_id, id) DO UPDATE SET remote_id = excluded.remote_id, message_id = excluded.message_id,
                        thread_id = excluded.thread_id, subject = excluded.subject, to_json = excluded.to_json, cc_json = excluded.cc_json,
                        bcc_json = excluded.bcc_json, body_html = excluded.body_html, sync_state = excluded.sync_state,
                        discarded = excluded.discarded, updated_at = excluded.updated_at
                    """,
                    draft.AccountId.Value, draft.Id, draft.RemoteId, draft.MessageId, draft.ThreadId, draft.Subject,
                    StoreJson.Encode(draft.To), StoreJson.Encode(draft.Cc), StoreJson.Encode(draft.Bcc), draft.BodyHtml,
                    draft.SyncState.Wire(), draft.IsDiscarded, Ms(draft.UpdatedAt));
            },
            cancellationToken);
    }

    public Task<Draft?> GetDraftAsync(AccountId accountId, string id, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne("SELECT * FROM drafts WHERE account_id = ? AND id = ?", accountId.Value, id) is { } row ? DraftFrom(row) : null,
            cancellationToken);

    /// <summary>The account's live drafts (not discarded), most recently edited first.</summary>
    public Task<IReadOnlyList<Draft>> GetDraftsAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Draft>>(
            db => [.. db.Query("SELECT * FROM drafts WHERE account_id = ? AND discarded = 0 ORDER BY updated_at DESC, id", accountId.Value).Select(DraftFrom)],
            cancellationToken);

    public Task DeleteDraftAsync(AccountId accountId, string id, CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("DELETE FROM drafts WHERE account_id = ? AND id = ?", accountId.Value, id), cancellationToken);

    internal static Draft DraftFrom(Row row) =>
        new(
            new AccountId(row.String("account_id")),
            row.String("id"),
            row.StringOrNull("remote_id"),
            row.StringOrNull("message_id"),
            row.StringOrNull("thread_id"),
            row.String("subject"),
            StoreJson.DecodeAddresses(row.String("to_json")),
            StoreJson.DecodeAddresses(row.String("cc_json")),
            StoreJson.DecodeAddresses(row.String("bcc_json")),
            row.String("body_html"),
            DraftSyncStateWire.Parse(row.String("sync_state")),
            row.Bool("discarded"),
            Date(row.Int64("updated_at")));

    // MARK: Outbox

    /// <summary>Queues a send; returns it with its id.</summary>
    public Task<OutboxSend> EnqueueAsync(OutboxSend send, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(send);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, send.AccountId);
                db.Execute(
                    """
                    INSERT INTO sends (account_id, draft_id, message_id_header, token, mime, thread_id, state, attempts, uncertain,
                        send_at, last_error, sent_message_id, sent_thread_id, first_attempt_at, created_at, updated_at)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                    """,
                    send.AccountId.Value, send.DraftId, send.MessageIdHeader, send.Token, send.Mime, send.ThreadId, send.State.Wire(),
                    send.Attempts, send.IsUncertain, Ms(send.SendAt), send.LastError, send.SentMessageId, send.SentThreadId,
                    Ms(send.FirstAttemptAt), Ms(send.CreatedAt), Ms(send.UpdatedAt));
                return send with { Id = db.LastInsertRowId };
            },
            cancellationToken);
    }

    public Task<OutboxSend?> GetSendAsync(long id, CancellationToken cancellationToken = default) =>
        ReadAsync(db => db.QueryOne("SELECT * FROM sends WHERE id = ?", id) is { } row ? SendFrom(row) : null, cancellationToken);

    public Task<IReadOnlyList<OutboxSend>> GetSendsAsync(
        AccountId accountId, IReadOnlyCollection<OutboxState>? states = null, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<OutboxSend>>(
            db => [.. db.Query("SELECT * FROM sends WHERE account_id = ? ORDER BY id", accountId.Value)
                .Select(SendFrom)
                .Where(send => states is null || states.Contains(send.State))],
            cancellationToken);

    /// <summary>Pending sends whose undo window has passed, oldest first.</summary>
    public Task<IReadOnlyList<OutboxSend>> GetDueSendsAsync(DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<OutboxSend>>(
            db => [.. db.Query(
                "SELECT * FROM sends WHERE state = 'pending' AND send_at <= ? ORDER BY send_at, id", Ms(now ?? DateTimeOffset.UtcNow)).Select(SendFrom)],
            cancellationToken);

    /// <summary>Undo send: only a still-pending send can be cancelled. Returns whether it was.</summary>
    public Task<bool> CancelSendAsync(long id, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                db.Execute(
                    "UPDATE sends SET state = 'cancelled', updated_at = ? WHERE id = ? AND state = 'pending'", Ms(now ?? DateTimeOffset.UtcNow), id);
                return db.ChangesCount > 0;
            },
            cancellationToken);

    /// <summary>Marks a send as attempted. From here on the outcome may be unknown (uncertain) until it is resolved.</summary>
    public Task BeginAttemptAsync(long sendId, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        UpdateSendAsync(
            sendId,
            "state = 'sending', attempts = attempts + 1, uncertain = 1, first_attempt_at = COALESCE(first_attempt_at, ?2), updated_at = ?2",
            [Ms(now ?? DateTimeOffset.UtcNow)],
            cancellationToken);

    public Task MarkSentAsync(long sendId, string messageId, string threadId, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        UpdateSendAsync(
            sendId,
            "state = 'sent', uncertain = 0, last_error = NULL, sent_message_id = ?2, sent_thread_id = ?3, updated_at = ?4",
            [messageId, threadId, Ms(now ?? DateTimeOffset.UtcNow)],
            cancellationToken);

    /// <summary><paramref name="uncertain"/>: the request may have reached Gmail, so look in Sent before retrying.</summary>
    public Task MarkSendFailedAsync(
        long sendId, string error, bool uncertain, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        UpdateSendAsync(
            sendId,
            "state = 'failed', uncertain = ?2, last_error = ?3, updated_at = ?4",
            [uncertain, error, Ms(now ?? DateTimeOffset.UtcNow)],
            cancellationToken);

    /// <summary>Puts a failed send back in the queue.</summary>
    public Task RetrySendAsync(long id, DateTimeOffset sendAt, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db => db.Execute(
                "UPDATE sends SET state = 'pending', send_at = ?, updated_at = ? WHERE id = ? AND state = 'failed'",
                Ms(sendAt), Ms(now ?? DateTimeOffset.UtcNow), id),
            cancellationToken);

    /// <summary><paramref name="setClause"/> is a fixed SET clause with positional parameters <c>?2...</c> (<c>?1</c> is the send id).</summary>
    private Task UpdateSendAsync(long id, string setClause, object?[] extra, CancellationToken cancellationToken) =>
        WriteAsync(
            db =>
            {
                db.Execute($"UPDATE sends SET {setClause} WHERE id = ?1", [id, .. extra]);
                if (db.ChangesCount == 0)
                {
                    throw StoreException.NotFound($"send {id}");
                }
            },
            cancellationToken);

    internal static OutboxSend SendFrom(Row row) =>
        new(
            new AccountId(row.String("account_id")),
            row.String("draft_id"),
            row.String("message_id_header"),
            row.String("token"),
            row.Bytes("mime"),
            Date(row.Int64("send_at")),
            row.Int64("id"),
            row.StringOrNull("thread_id"),
            OutboxStateWire.Parse(row.String("state")),
            row.Int("attempts"),
            row.Bool("uncertain"),
            row.StringOrNull("last_error"),
            row.StringOrNull("sent_message_id"),
            row.StringOrNull("sent_thread_id"),
            row.Int64OrNull("first_attempt_at") is { } first ? Date(first) : null,
            Date(row.Int64("created_at")),
            Date(row.Int64("updated_at")));

    // MARK: Scheduled sends

    public Task ScheduleAsync(ScheduledSend item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, item.AccountId);
                db.Execute(
                    """
                    INSERT INTO scheduled (account_id, draft_id, send_at, created_at, send_id, late) VALUES (?, ?, ?, ?, ?, ?)
                    ON CONFLICT(account_id, draft_id) DO UPDATE SET send_at = excluded.send_at, send_id = excluded.send_id, late = excluded.late
                    """,
                    item.AccountId.Value, item.DraftId, Ms(item.SendAt), Ms(item.CreatedAt), item.SendId, item.IsLate);
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<ScheduledSend>> GetScheduledSendsAsync(AccountId? accountId = null, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<ScheduledSend>>(
            db => [.. db.Query("SELECT * FROM scheduled ORDER BY send_at, draft_id")
                .Select(ScheduledFrom)
                .Where(item => accountId is null || item.AccountId == accountId)],
            cancellationToken);

    /// <summary>Scheduled drafts whose time has come and that were not handed to the outbox yet.</summary>
    public Task<IReadOnlyList<ScheduledSend>> GetDueScheduledSendsAsync(DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<ScheduledSend>>(
            db => [.. db.Query(
                "SELECT * FROM scheduled WHERE send_id IS NULL AND send_at <= ? ORDER BY send_at, draft_id", Ms(now ?? DateTimeOffset.UtcNow)).Select(ScheduledFrom)],
            cancellationToken);

    /// <summary>Records the outbox entry a scheduled draft turned into.</summary>
    public Task LinkScheduledAsync(AccountId accountId, string draftId, long sendId, bool isLate, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db => db.Execute(
                "UPDATE scheduled SET send_id = ?, late = ? WHERE account_id = ? AND draft_id = ?", sendId, isLate, accountId.Value, draftId),
            cancellationToken);

    public Task RemoveScheduledAsync(AccountId accountId, string draftId, CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("DELETE FROM scheduled WHERE account_id = ? AND draft_id = ?", accountId.Value, draftId), cancellationToken);

    private static ScheduledSend ScheduledFrom(Row row) =>
        new(
            new AccountId(row.String("account_id")),
            row.String("draft_id"),
            Date(row.Int64("send_at")),
            Date(row.Int64("created_at")),
            row.Int64OrNull("send_id"),
            row.Bool("late"));
}
