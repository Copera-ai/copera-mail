using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

/// <summary>
/// What an IMAP header fetch of [Gmail]/All Mail gives for one message (UID, FLAGS, X-GM-MSGID/THRID/LABELS, INTERNALDATE, size and a
/// few header fields). <see cref="MessageId"/> / <see cref="ThreadId"/> are the lowercase hex of X-GM-MSGID / X-GM-THRID.
/// </summary>
public sealed record MessageHeaderRecord
{
    /// <summary>The message's UID in [Gmail]/All Mail; <c>null</c> for a message that only sits in Trash or Spam (they are not in All Mail).</summary>
    public uint? AllMailUid { get; init; }

    public required string MessageId { get; init; }

    public required string ThreadId { get; init; }

    public DateTimeOffset InternalDate { get; init; }

    public int SizeEstimate { get; init; }

    public string Subject { get; init; } = string.Empty;

    public EmailAddress? From { get; init; }

    public ValueList<EmailAddress> To { get; init; } = ValueList<EmailAddress>.Empty;

    public ValueList<EmailAddress> Cc { get; init; } = ValueList<EmailAddress>.Empty;

    public ValueList<EmailAddress> ReplyTo { get; init; } = ValueList<EmailAddress>.Empty;

    public DateTimeOffset? DateHeader { get; init; }

    public string? RfcMessageId { get; init; }

    public string? InReplyTo { get; init; }

    public ValueList<string> References { get; init; } = ValueList<string>.Empty;

    public string? ListId { get; init; }

    public string Snippet { get; init; } = string.Empty;

    /// <summary>From the <c>BODYSTRUCTURE</c> fetched with the headers: the message has a part that is an attachment.</summary>
    public bool HasAttachments { get; init; }

    /// <summary>
    /// Label ids as the store keeps them: system ids (<c>INBOX</c>, <c>SENT</c>...) and user labels by IMAP name, plus <c>UNREAD</c>
    /// (no \Seen) and <c>STARRED</c> (\Flagged).
    /// </summary>
    public ValueList<string> LabelIds { get; init; } = ValueList<string>.Empty;
}

/// <summary>What <see cref="MailStore.UpsertHeadersAsync"/> did.</summary>
/// <param name="InsertedMessageIds">Messages the store had not seen (new mail, for notifications and login-code detection).</param>
/// <param name="UpdatedCount">Records for messages already stored: their UID and labels were refreshed, their headers kept.</param>
/// <param name="ThreadIds">Every thread the batch touched.</param>
public sealed record HeaderUpsertSummary(IReadOnlyList<string> InsertedMessageIds, int UpdatedCount, IReadOnlySet<string> ThreadIds);

/// <summary>A label change of the message at <see cref="AllMailUid"/>.</summary>
public sealed record LabelDelta(uint AllMailUid, IReadOnlyList<string> Add, IReadOnlyList<string> Remove)
{
    public LabelDelta(uint allMailUid)
        : this(allMailUid, [], [])
    {
    }
}

/// <summary>Store APIs for the IMAP sync, keyed by the UID in [Gmail]/All Mail.</summary>
public sealed partial class MailStore
{
    // MARK: Header batches

    /// <summary>
    /// Stores a batch of headers in one transaction: messages, labels, thread aggregation (summary, participants, per-label counters),
    /// search index and harvested contacts. Known messages only get their UID and labels refreshed.
    /// </summary>
    public Task<HeaderUpsertSummary> UpsertHeadersAsync(
        AccountId accountId, IReadOnlyList<MessageHeaderRecord> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                return UpsertHeaders(db, accountId, records);
            },
            cancellationToken);
    }

    private static HeaderUpsertSummary UpsertHeaders(Db db, AccountId accountId, IReadOnlyList<MessageHeaderRecord> records)
    {
        var account = accountId.Value;
        var threadPks = Lookup(db, "threads", account, records.Select(record => record.ThreadId)).ToDictionary(pair => pair.Key, pair => pair.Value.Pk, StringComparer.Ordinal);
        var known = Lookup(db, "messages", account, records.Select(record => record.MessageId));
        var usedUids = UidOwners(db, account, records.Where(record => record.AllMailUid.HasValue).Select(record => record.AllMailUid!.Value));
        var touched = new HashSet<long>();
        var inserted = new List<string>();
        var updated = 0;
        var tally = new Dictionary<string, (EmailAddress Address, int Count)>(StringComparer.Ordinal);
        long newest = 0;
        foreach (var record in records)
        {
            long threadPk;
            if (threadPks.TryGetValue(record.ThreadId, out var cached))
            {
                threadPk = cached;
            }
            else
            {
                db.Execute("INSERT INTO threads (account_id, id) VALUES (?, ?) ON CONFLICT(account_id, id) DO NOTHING", account, record.ThreadId);
                threadPk = db.LastInsertRowId;
                threadPks[record.ThreadId] = threadPk;
            }

            touched.Add(threadPk);
            var date = Ms(record.InternalDate);
            long? uid = record.AllMailUid is { } allMailUid ? allMailUid : null;
            if (record.AllMailUid is { } claimed && usedUids.TryGetValue(claimed, out var owner) && owner != record.MessageId)
            {
                db.Execute("UPDATE messages SET allmail_uid = NULL WHERE account_id = ? AND allmail_uid = ? AND id != ?", account, (long)claimed, record.MessageId);
            }

            long messagePk;
            if (known.TryGetValue(record.MessageId, out var existing))
            {
                messagePk = existing.Pk;
                if (existing.ThreadPk != threadPk)
                {
                    touched.Add(existing.ThreadPk);
                }

                db.Execute("UPDATE messages SET allmail_uid = ?, thread_pk = ?, has_attachments = MAX(has_attachments, ?) WHERE pk = ?", uid, threadPk, record.HasAttachments, messagePk);
                db.Execute("DELETE FROM message_labels WHERE message_pk = ?", messagePk);
                updated++;
            }
            else
            {
                db.Execute(
                    """
                    INSERT INTO messages (account_id, id, thread_pk, internal_date, allmail_uid, size_estimate, snippet, subject, from_name, from_email,
                        to_json, cc_json, reply_to_json, date_header, rfc_message_id, in_reply_to, references_json, list_id, has_attachments)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                    """,
                    account, record.MessageId, threadPk, date, uid, record.SizeEstimate, record.Snippet, record.Subject,
                    record.From?.Name, record.From?.Email, StoreJson.Encode(record.To), StoreJson.Encode(record.Cc), StoreJson.Encode(record.ReplyTo),
                    Ms(record.DateHeader), record.RfcMessageId, record.InReplyTo, StoreJson.Encode(record.References), record.ListId, record.HasAttachments);
                messagePk = db.LastInsertRowId;
                inserted.Add(record.MessageId);
                IndexNew(db, messagePk, record);
                foreach (var address in new[] { record.From }.OfType<EmailAddress>().Concat(record.To).Concat(record.Cc).Where(address => address.Email.Length > 0))
                {
                    TallyContact(tally, address);
                }

                newest = Math.Max(newest, date);
            }

            foreach (var label in record.LabelIds.Distinct(StringComparer.Ordinal))
            {
                db.Execute("INSERT INTO message_labels (message_pk, label_id, account_id, internal_date) VALUES (?, ?, ?, ?)", messagePk, label, account, date);
            }
        }

        if (tally.Count > 0)
        {
            AddContacts(db, accountId, tally, newest);
        }

        foreach (var thread in touched)
        {
            RefreshThread(db, thread);
        }

        return new HeaderUpsertSummary(inserted, updated, threadPks.Keys.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary><c>pk</c> and (for messages) <c>thread_pk</c> of the rows whose <c>id</c> is one of <paramref name="values"/>, in chunks.</summary>
    private static Dictionary<string, (long Pk, long ThreadPk)> Lookup(Db db, string table, string account, IEnumerable<string> values)
    {
        var found = new Dictionary<string, (long Pk, long ThreadPk)>(StringComparer.Ordinal);
        var column = table == "messages" ? "thread_pk" : "pk";
        foreach (var chunk in values.Distinct(StringComparer.Ordinal).Chunk(500))
        {
            object?[] arguments = [account, .. chunk];
            var sql = $"SELECT id, pk, {column} AS other FROM {table} WHERE account_id = ? AND id IN ({Db.QuestionMarks(chunk.Length)})";
            foreach (var row in db.Query(sql, arguments))
            {
                found[row.String("id")] = (row.Int64("pk"), row.Int64("other"));
            }
        }

        return found;
    }

    /// <summary>Message id that currently holds each of these All Mail UIDs.</summary>
    private static Dictionary<uint, string> UidOwners(Db db, string account, IEnumerable<uint> uids)
    {
        var found = new Dictionary<uint, string>();
        foreach (var chunk in uids.Distinct().Chunk(500))
        {
            object?[] arguments = [account, .. chunk.Select(uid => (object?)(long)uid)];
            var sql = $"SELECT allmail_uid, id FROM messages WHERE account_id = ? AND allmail_uid IN ({Db.QuestionMarks(chunk.Length)})";
            foreach (var row in db.Query(sql, arguments))
            {
                found[unchecked((uint)row.Int64("allmail_uid"))] = row.String("id");
            }
        }

        return found;
    }

    /// <summary>Search rows of a message that was just inserted (nothing to delete first). CJK text also goes to the trigram table.</summary>
    private static void IndexNew(Db db, long pk, MessageHeaderRecord record)
    {
        var sender = string.Join(" ", new[] { record.From?.Name, record.From?.Email }.OfType<string>());
        var recipients = string.Join(
            " ", record.To.Concat(record.Cc).Select(address => string.Join(" ", new[] { address.Name, address.Email }.OfType<string>())));
        string[] columns = [record.Subject, sender, recipients, record.Snippet];
        db.Execute(
            "INSERT INTO messages_fts (rowid, subject, sender, recipients, snippet, body) VALUES (?, ?, ?, ?, ?, '')",
            pk, columns[0], columns[1], columns[2], columns[3]);
        if (columns.Any(ContainsCjk))
        {
            IndexRow(db, pk, columns, bodyText: null);
        }
    }

    // MARK: Deltas

    /// <summary>
    /// Applies label deltas keyed by All Mail UID (a CONDSTORE change, or a local action replayed). Unknown UIDs are skipped.
    /// Returns the deltas that changed something, by message id.
    /// </summary>
    public Task<IReadOnlyList<OperationChange>> ApplyLabelDeltasAsync(
        AccountId accountId, IReadOnlyList<LabelDelta> deltas, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        return WriteAsync(
            db =>
            {
                var ids = MessageIdsByUid(db, accountId, deltas.Select(delta => delta.AllMailUid));
                IReadOnlyList<OperationChange> changes =
                [
                    .. deltas.Where(delta => ids.ContainsKey(delta.AllMailUid))
                        .Select(delta => new OperationChange(ids[delta.AllMailUid], delta.Add.ToValueList(), delta.Remove.ToValueList())),
                ];
                return ApplyLabelChanges(db, accountId, changes);
            },
            cancellationToken);
    }

    /// <summary>
    /// Makes the labels of each message equal to the given set (what FETCH FLAGS X-GM-LABELS returns for changed messages). Unknown UIDs
    /// are skipped. Returns the deltas that changed something, by message id.
    /// </summary>
    public Task<IReadOnlyList<OperationChange>> SetLabelsAsync(
        AccountId accountId, IReadOnlyDictionary<uint, IReadOnlyList<string>> labelsByUid, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(labelsByUid);
        return WriteAsync(
            db =>
            {
                var ids = MessageIdsByUid(db, accountId, labelsByUid.Keys);
                var changes = new List<OperationChange>();
                foreach (var (uid, labels) in labelsByUid)
                {
                    if (!ids.TryGetValue(uid, out var id))
                    {
                        continue;
                    }

                    var current = db.Strings(
                        "SELECT l.label_id FROM message_labels l JOIN messages m ON m.pk = l.message_pk WHERE m.account_id = ? AND m.id = ?",
                        accountId.Value, id).ToHashSet(StringComparer.Ordinal);
                    var wanted = labels.ToHashSet(StringComparer.Ordinal);
                    var add = wanted.Where(label => !current.Contains(label)).ToList();
                    var remove = current.Where(label => !wanted.Contains(label)).ToList();
                    if (add.Count > 0 || remove.Count > 0)
                    {
                        changes.Add(new OperationChange(id, add.ToValueList(), remove.ToValueList()));
                    }
                }

                return ApplyLabelChanges(db, accountId, changes);
            },
            cancellationToken);
    }

    /// <summary>Deletes the messages at these All Mail UIDs (expunged remotely) and refreshes their threads. Returns how many existed.</summary>
    public async Task<int> DeleteMessagesByUidAsync(
        AccountId accountId, IReadOnlyCollection<uint> allMailUids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(allMailUids);
        var deleted = await WriteAsync(
            db =>
            {
                var ids = MessageIdsByUid(db, accountId, allMailUids);
                var threads = new HashSet<long>();
                foreach (var id in ids.Values)
                {
                    if (db.Scalar<long?>("SELECT thread_pk FROM messages WHERE account_id = ? AND id = ?", accountId.Value, id) is { } thread)
                    {
                        threads.Add(thread);
                    }

                    db.Execute("DELETE FROM messages WHERE account_id = ? AND id = ?", accountId.Value, id);
                }

                foreach (var thread in threads)
                {
                    RefreshThread(db, thread);
                }

                return ids.Count;
            },
            cancellationToken).ConfigureAwait(false);
        await PurgeBlobTrashAsync(cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    // MARK: UID lookups

    /// <summary>Every All Mail UID the account has stored, ascending (the local side of the expunge diff).</summary>
    public Task<IReadOnlyList<uint>> GetAllMailUidsAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<uint>>(
            db => [.. db.Int64s(
                "SELECT allmail_uid FROM messages WHERE account_id = ? AND allmail_uid IS NOT NULL ORDER BY allmail_uid", accountId.Value)
                .Select(value => unchecked((uint)value))],
            cancellationToken);

    /// <summary>The All Mail UID of each message id that has one (to replay a journal entry on the server).</summary>
    public Task<IReadOnlyDictionary<string, uint>> GetAllMailUidsAsync(
        AccountId accountId, IReadOnlyCollection<string> messageIds, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyDictionary<string, uint>>(
            db =>
            {
                var found = new Dictionary<string, uint>(StringComparer.Ordinal);
                foreach (var id in messageIds)
                {
                    if (db.Scalar<long?>(
                            "SELECT allmail_uid FROM messages WHERE account_id = ? AND id = ? AND allmail_uid IS NOT NULL", accountId.Value, id) is { } uid)
                    {
                        found[id] = unchecked((uint)uid);
                    }
                }

                return found;
            },
            cancellationToken);

    /// <summary>Label id to IMAP special-use role (<c>inbox</c>, <c>sent</c>, <c>drafts</c>, <c>trash</c>, <c>spam</c>, <c>starred</c>, <c>important</c>, <c>all</c>) for the labels that have one.</summary>
    public Task<IReadOnlyDictionary<string, string>> GetSystemRolesAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyDictionary<string, string>>(
            db => db.Query("SELECT id, system_role FROM labels WHERE account_id = ? AND system_role IS NOT NULL", accountId.Value)
                .ToDictionary(row => row.String("id"), row => row.String("system_role"), StringComparer.Ordinal),
            cancellationToken);

    private static Dictionary<uint, string> MessageIdsByUid(Db db, AccountId accountId, IEnumerable<uint> uids)
    {
        var found = new Dictionary<uint, string>();
        foreach (var uid in uids.Distinct())
        {
            if (db.Scalar<string>("SELECT id FROM messages WHERE account_id = ? AND allmail_uid = ?", accountId.Value, (long)uid) is { } id)
            {
                found[uid] = id;
            }
        }

        return found;
    }

    // MARK: Extras for the sync

    /// <summary>The ids of the account's messages that carry <paramref name="labelId"/> (the local side of a Trash or Spam diff).</summary>
    public Task<IReadOnlyList<string>> GetMessageIdsByLabelAsync(AccountId accountId, string labelId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<string>>(
            db => db.Strings(
                """
                SELECT m.id FROM messages m JOIN message_labels l ON l.message_pk = m.pk
                WHERE m.account_id = ? AND l.label_id = ?
                """,
                accountId.Value, labelId),
            cancellationToken);

    /// <summary>Sets the snippet of messages (known once their body was read) and refreshes their threads. Unknown ids are skipped.</summary>
    public Task UpdateSnippetsAsync(AccountId accountId, IReadOnlyDictionary<string, string> snippets, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snippets);
        if (snippets.Count == 0)
        {
            return Task.CompletedTask;
        }

        return WriteAsync(
            db =>
            {
                var threads = new HashSet<long>();
                foreach (var (id, snippet) in snippets)
                {
                    if (db.QueryOne("SELECT pk, thread_pk FROM messages WHERE account_id = ? AND id = ?", accountId.Value, id) is not { } row)
                    {
                        continue;
                    }

                    db.Execute("UPDATE messages SET snippet = ? WHERE pk = ?", snippet, row.Int64("pk"));
                    db.Execute("UPDATE messages_fts SET snippet = ? WHERE rowid = ?", snippet, row.Int64("pk"));
                    threads.Add(row.Int64("thread_pk"));
                }

                foreach (var thread in threads)
                {
                    RefreshThread(db, thread);
                }
            },
            cancellationToken);
    }

    /// <summary>Forgets the All Mail UID of these messages (they moved to Trash or Spam, which are not in All Mail).</summary>
    public Task ClearAllMailUidsAsync(AccountId accountId, IReadOnlyCollection<string> messageIds, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                foreach (var id in messageIds)
                {
                    db.Execute("UPDATE messages SET allmail_uid = NULL WHERE account_id = ? AND id = ?", accountId.Value, id);
                }
            },
            cancellationToken);

    /// <summary>Replaces the attachment list of a message (known once its body was read) and refreshes its thread.</summary>
    public Task SetAttachmentsAsync(
        AccountId accountId, string messageId, IReadOnlyList<Attachment> attachments, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        return WriteAsync(
            db =>
            {
                if (db.QueryOne("SELECT pk, thread_pk FROM messages WHERE account_id = ? AND id = ?", accountId.Value, messageId) is not { } row)
                {
                    return;
                }

                StoreAttachments(db, row.Int64("pk"), attachments);
                // The parsed body is exact: it replaces what the header-time BODYSTRUCTURE guessed.
                db.Execute("UPDATE messages SET has_attachments = ? WHERE pk = ?", attachments.Any(item => !item.IsInline), row.Int64("pk"));
                RefreshThread(db, row.Int64("thread_pk"));
            },
            cancellationToken);
    }
}
