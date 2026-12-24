using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    // MARK: Upsert

    /// <summary>
    /// Stores a thread as the sync read it: upserts every message (labels and attachments included), and, when
    /// <paramref name="replacing"/> is true, deletes local messages of that thread that <paramref name="messages"/> no longer lists.
    /// </summary>
    public Task UpsertThreadAsync(
        AccountId accountId,
        string threadId,
        IReadOnlyList<Message> messages,
        ulong? historyId = null,
        bool replacing = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                var pk = EnsureThread(db, accountId, threadId, historyId);
                var touched = new HashSet<long> { pk };
                foreach (var message in messages)
                {
                    if (message.AccountId != accountId || message.ThreadId != threadId)
                    {
                        throw StoreException.InvalidState($"message {message.Id} does not belong to thread {threadId} of this account");
                    }

                    if (StoreMessage(db, message, pk) is { } moved && moved != pk)
                    {
                        touched.Add(moved);
                    }
                }

                if (replacing)
                {
                    var keep = messages.Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var id in db.Strings("SELECT id FROM messages WHERE thread_pk = ?", pk).Where(id => !keep.Contains(id)))
                    {
                        db.Execute("DELETE FROM messages WHERE account_id = ? AND id = ?", accountId.Value, id);
                    }
                }

                foreach (var thread in touched)
                {
                    RefreshThread(db, thread);
                }
            },
            cancellationToken);
    }

    /// <summary>Upserts loose messages (grouping them by thread), without deleting anything.</summary>
    public async Task UpsertAsync(IEnumerable<Message> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        foreach (var group in messages.GroupBy(message => (message.AccountId, message.ThreadId)))
        {
            await UpsertThreadAsync(group.Key.AccountId, group.Key.ThreadId, [.. group], replacing: false, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
    }

    internal static long EnsureThread(Db db, AccountId accountId, string threadId, ulong? historyId)
    {
        db.Execute(
            """
            INSERT INTO threads (account_id, id, history_id) VALUES (?, ?, ?)
            ON CONFLICT(account_id, id) DO UPDATE SET history_id = COALESCE(excluded.history_id, history_id)
            """,
            accountId.Value, threadId, historyId is { } history ? BitPattern(history) : null);
        return db.Scalar<long?>("SELECT pk FROM threads WHERE account_id = ? AND id = ?", accountId.Value, threadId)
            ?? throw StoreException.NotFound($"thread {threadId}");
    }

    /// <summary>Writes one message; returns the thread pk it used to belong to (when it differs from <paramref name="threadPk"/>).</summary>
    internal static long? StoreMessage(Db db, Message message, long threadPk)
    {
        var previousThread = db.Scalar<long?>(
            "SELECT thread_pk FROM messages WHERE account_id = ? AND id = ?", message.AccountId.Value, message.Id);
        db.Execute(
            """
            INSERT INTO messages (account_id, id, thread_pk, internal_date, history_id, size_estimate, snippet, subject, from_name, from_email,
                to_json, cc_json, bcc_json, reply_to_json, date_header, rfc_message_id, in_reply_to, references_json, list_id)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            ON CONFLICT(account_id, id) DO UPDATE SET
                thread_pk = excluded.thread_pk, internal_date = excluded.internal_date, history_id = excluded.history_id,
                size_estimate = excluded.size_estimate, snippet = excluded.snippet, subject = excluded.subject,
                from_name = excluded.from_name, from_email = excluded.from_email, to_json = excluded.to_json,
                cc_json = excluded.cc_json, bcc_json = excluded.bcc_json, reply_to_json = excluded.reply_to_json,
                date_header = excluded.date_header, rfc_message_id = excluded.rfc_message_id, in_reply_to = excluded.in_reply_to,
                references_json = excluded.references_json, list_id = excluded.list_id
            """,
            message.AccountId.Value, message.Id, threadPk, Ms(message.InternalDate),
            message.HistoryId is { } history ? BitPattern(history) : null,
            message.SizeEstimate, message.Snippet, message.Subject, message.From?.Name, message.From?.Email,
            StoreJson.Encode(message.To), StoreJson.Encode(message.Cc), StoreJson.Encode(message.Bcc), StoreJson.Encode(message.ReplyTo),
            Ms(message.DateHeader), message.RfcMessageId, message.InReplyTo, StoreJson.Encode(message.References), message.ListId);
        var pk = db.Scalar<long?>("SELECT pk FROM messages WHERE account_id = ? AND id = ?", message.AccountId.Value, message.Id)
            ?? throw StoreException.NotFound($"message {message.Id}");

        db.Execute("DELETE FROM message_labels WHERE message_pk = ?", pk);
        foreach (var label in message.LabelIds.Distinct(StringComparer.Ordinal))
        {
            db.Execute(
                "INSERT INTO message_labels (message_pk, label_id, account_id, internal_date) VALUES (?, ?, ?, ?)",
                pk, label, message.AccountId.Value, Ms(message.InternalDate));
        }

        StoreAttachments(db, pk, message.Attachments);
        IndexMessage(db, pk, message, bodyText: null);
        return previousThread;
    }

    private static void StoreAttachments(Db db, long messagePk, IReadOnlyList<Attachment> attachments)
    {
        var keep = attachments.Select(item => item.PartId).ToHashSet(StringComparer.Ordinal);
        foreach (var part in db.Strings("SELECT part_id FROM attachments WHERE message_pk = ?", messagePk).Where(part => !keep.Contains(part)))
        {
            db.Execute("DELETE FROM attachments WHERE message_pk = ? AND part_id = ?", messagePk, part);
        }

        foreach (var item in attachments)
        {
            db.Execute(
                """
                INSERT INTO attachments (message_pk, part_id, attachment_id, filename, mime_type, size, content_id, inline)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(message_pk, part_id) DO UPDATE SET attachment_id = excluded.attachment_id, filename = excluded.filename,
                    mime_type = excluded.mime_type, size = excluded.size, content_id = excluded.content_id, inline = excluded.inline
                """,
                messagePk, item.PartId, item.AttachmentId, item.Filename, item.MimeType, item.Size, item.ContentId, item.IsInline);
        }
    }

    // MARK: Derived thread data

    /// <summary>Recomputes the thread summary and <c>thread_labels</c> from its messages; deletes the thread if it has none.</summary>
    internal static void RefreshThread(Db db, long pk)
    {
        var rows = db.Query(
            "SELECT pk, subject, snippet, internal_date, from_name, from_email FROM messages WHERE thread_pk = ? ORDER BY internal_date, pk",
            pk);
        if (rows.Count == 0)
        {
            db.Execute("DELETE FROM threads WHERE pk = ?", pk);
            return;
        }

        var first = rows[0];
        var last = rows[^1];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var participants = new List<EmailAddress>();
        foreach (var row in rows)
        {
            if (row.StringOrNull("from_email") is { } email && seen.Add(email.ToLowerInvariant()))
            {
                participants.Add(new EmailAddress(email, row.StringOrNull("from_name")));
            }
        }

        var hasAttachments = db.Exists(
            "SELECT EXISTS (SELECT 1 FROM attachments a JOIN messages m ON m.pk = a.message_pk WHERE m.thread_pk = ? AND a.inline = 0)", pk);
        db.Execute(
            """
            UPDATE threads SET subject = ?, snippet = ?, first_date = ?, last_date = ?, message_count = ?,
                participants_json = ?, has_attachments = ? WHERE pk = ?
            """,
            first.String("subject"), last.String("snippet"), first.Int64("internal_date"), last.Int64("internal_date"), rows.Count,
            StoreJson.Encode(participants), hasAttachments, pk);
        db.Execute("DELETE FROM thread_labels WHERE thread_pk = ?", pk);
        db.Execute(
            """
            INSERT INTO thread_labels (thread_pk, label_id, account_id, last_date, message_count, unread_count)
            SELECT m.thread_pk, ml.label_id, ml.account_id, MAX(ml.internal_date), COUNT(*), SUM(u.message_pk IS NOT NULL)
            FROM messages m
            JOIN message_labels ml ON ml.message_pk = m.pk
            LEFT JOIN message_labels u ON u.message_pk = m.pk AND u.label_id = 'UNREAD'
            WHERE m.thread_pk = ?
            GROUP BY ml.label_id
            """,
            pk);
    }

    // MARK: Label mutations

    /// <summary>
    /// Applies a label delta to the given messages (what history or a local action says). Returns the deltas that actually
    /// changed something.
    /// </summary>
    public Task<IReadOnlyList<OperationChange>> ModifyLabelsAsync(
        AccountId accountId,
        IReadOnlyList<string> messageIds,
        IReadOnlyList<string> add,
        IReadOnlyList<string> remove,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(remove);
        return WriteAsync(
            db => ApplyLabelChanges(
                db, accountId, [.. messageIds.Select(id => new OperationChange(id, add.ToValueList(), remove.ToValueList()))]),
            cancellationToken);
    }

    /// <summary>Applies each delta, skipping label changes already in effect, refreshes the threads and returns the effective deltas.</summary>
    internal static IReadOnlyList<OperationChange> ApplyLabelChanges(Db db, AccountId accountId, IReadOnlyList<OperationChange> changes)
    {
        var effective = new List<OperationChange>();
        var threads = new HashSet<long>();
        foreach (var change in changes)
        {
            if (db.QueryOne(
                    "SELECT pk, thread_pk, internal_date FROM messages WHERE account_id = ? AND id = ?", accountId.Value, change.MessageId) is not { } row)
            {
                continue;
            }

            var pk = row.Int64("pk");
            var current = db.Strings("SELECT label_id FROM message_labels WHERE message_pk = ?", pk).ToHashSet(StringComparer.Ordinal);
            var toAdd = change.Add.Distinct(StringComparer.Ordinal).Where(label => !current.Contains(label)).ToList();
            var toRemove = change.Remove.Distinct(StringComparer.Ordinal).Where(current.Contains).ToList();
            if (toAdd.Count == 0 && toRemove.Count == 0)
            {
                continue;
            }

            foreach (var label in toAdd)
            {
                db.Execute(
                    "INSERT INTO message_labels (message_pk, label_id, account_id, internal_date) VALUES (?, ?, ?, ?)",
                    pk, label, accountId.Value, row.Int64("internal_date"));
            }

            foreach (var label in toRemove)
            {
                db.Execute("DELETE FROM message_labels WHERE message_pk = ? AND label_id = ?", pk, label);
            }

            threads.Add(row.Int64("thread_pk"));
            effective.Add(new OperationChange(change.MessageId, toAdd.ToValueList(), toRemove.ToValueList()));
        }

        foreach (var thread in threads)
        {
            RefreshThread(db, thread);
        }

        return effective;
    }

    // MARK: Deletion

    public async Task DeleteMessagesAsync(AccountId accountId, IReadOnlyList<string> messageIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        await WriteAsync(
            db =>
            {
                var threads = new HashSet<long>();
                foreach (var id in messageIds)
                {
                    if (db.Scalar<long?>("SELECT thread_pk FROM messages WHERE account_id = ? AND id = ?", accountId.Value, id) is { } thread)
                    {
                        threads.Add(thread);
                        db.Execute("DELETE FROM messages WHERE account_id = ? AND id = ?", accountId.Value, id);
                    }
                }

                foreach (var thread in threads)
                {
                    RefreshThread(db, thread);
                }
            },
            cancellationToken).ConfigureAwait(false);
        await PurgeTrashedBlobsAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteThreadAsync(AccountId accountId, string threadId, CancellationToken cancellationToken = default)
    {
        await WriteAsync(
            db => db.Execute("DELETE FROM threads WHERE account_id = ? AND id = ?", accountId.Value, threadId),
            cancellationToken).ConfigureAwait(false);
        await PurgeTrashedBlobsAsync(cancellationToken).ConfigureAwait(false);
    }

    // MARK: Reading

    public Task<MailThread?> GetThreadAsync(AccountId accountId, string id, CancellationToken cancellationToken = default) =>
        ReadAsync(db => FetchThread(db, accountId, id), cancellationToken);

    public Task<IReadOnlyList<string>> GetMessageIdsAsync(AccountId accountId, string threadId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<string>>(
            db => db.Strings(
                """
                SELECT m.id FROM messages m JOIN threads t ON t.pk = m.thread_pk
                WHERE t.account_id = ? AND t.id = ? ORDER BY m.internal_date, m.pk
                """,
                accountId.Value, threadId),
            cancellationToken);

    /// <summary>The messages of a thread, oldest first, with labels and attachments.</summary>
    public Task<IReadOnlyList<Message>> GetMessagesAsync(AccountId accountId, string threadId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<Message>>(
            db => [.. db.Query(
                    """
                    SELECT m.* FROM messages m JOIN threads t ON t.pk = m.thread_pk
                    WHERE t.account_id = ? AND t.id = ? ORDER BY m.internal_date, m.pk
                    """,
                    accountId.Value, threadId).Select(row => MessageFrom(db, row, accountId, threadId))],
            cancellationToken);

    public Task<Message?> GetMessageAsync(AccountId accountId, string id, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne(
                "SELECT m.*, t.id AS thread_id FROM messages m JOIN threads t ON t.pk = m.thread_pk WHERE m.account_id = ? AND m.id = ?",
                accountId.Value, id) is { } row
                ? MessageFrom(db, row, accountId, row.String("thread_id"))
                : null,
            cancellationToken);

    /// <summary>Looks a message up by its RFC 5322 Message-ID header.</summary>
    public async Task<Message?> GetMessageByRfcIdAsync(AccountId accountId, string rfcMessageId, CancellationToken cancellationToken = default)
    {
        var id = await ReadAsync(
            db => db.Scalar<string>(
                "SELECT id FROM messages WHERE account_id = ? AND rfc_message_id = ? LIMIT 1", accountId.Value, rfcMessageId),
            cancellationToken).ConfigureAwait(false);
        return id is null ? null : await GetMessageAsync(accountId, id, cancellationToken).ConfigureAwait(false);
    }

    private static Message MessageFrom(Db db, Row row, AccountId accountId, string threadId)
    {
        var pk = row.Int64("pk");
        var labels = db.Strings("SELECT label_id FROM message_labels WHERE message_pk = ? ORDER BY label_id", pk);
        var attachments = db.Query("SELECT * FROM attachments WHERE message_pk = ? ORDER BY pk", pk).Select(item => new Attachment(
            item.String("part_id"),
            item.StringOrNull("attachment_id"),
            item.String("filename"),
            item.String("mime_type"),
            item.Int("size"),
            item.StringOrNull("content_id"),
            item.Bool("inline")));
        var fromEmail = row.StringOrNull("from_email");
        return new Message(
            row.String("id"),
            accountId,
            threadId,
            Date(row.Int64("internal_date")),
            FromBitPattern(row.Int64OrNull("history_id")),
            row.Int("size_estimate"),
            row.String("snippet"),
            row.String("subject"),
            fromEmail is null ? null : new EmailAddress(fromEmail, row.StringOrNull("from_name")),
            StoreJson.DecodeAddresses(row.String("to_json")),
            StoreJson.DecodeAddresses(row.String("cc_json")),
            StoreJson.DecodeAddresses(row.String("bcc_json")),
            StoreJson.DecodeAddresses(row.String("reply_to_json")),
            row.Int64OrNull("date_header") is { } dateHeader ? Date(dateHeader) : null,
            row.StringOrNull("rfc_message_id"),
            row.StringOrNull("in_reply_to"),
            StoreJson.DecodeStrings(row.String("references_json")),
            row.StringOrNull("list_id"),
            labels.ToValueList(),
            attachments.ToValueList());
    }
}
