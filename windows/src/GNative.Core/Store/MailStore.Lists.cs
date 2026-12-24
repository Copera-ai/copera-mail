using System.Runtime.CompilerServices;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

/// <summary>Who wrote and who received the newest message of a thread: what a list row shows, without loading the thread's messages.</summary>
public sealed record ThreadEnds(EmailAddress? From, EmailAddress? FirstRecipient);

public sealed partial class MailStore
{
    private const int EndsChunk = 500;

    private const string ThreadColumns =
        """
        t.pk AS pk, t.id AS id, t.account_id AS account_id, t.history_id AS history_id, t.subject AS subject, t.snippet AS snippet,
        t.first_date AS first_date, t.last_date AS last_date, t.message_count AS message_count,
        t.participants_json AS participants_json, t.has_attachments AS has_attachments,
        (SELECT message_count FROM thread_labels u WHERE u.thread_pk = t.pk AND u.label_id = 'UNREAD') AS unread,
        (SELECT group_concat(label_id, char(31)) FROM thread_labels l WHERE l.thread_pk = t.pk) AS labels
        """;

    // MARK: Mailbox lists

    /// <summary>
    /// The sender and first recipient of the newest message of each thread, in one query per 500 threads. Threads that are not
    /// in the store are left out.
    /// </summary>
    public Task<IReadOnlyDictionary<string, ThreadEnds>> GetThreadEndsAsync(
        AccountId accountId, IReadOnlyList<string> threadIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(threadIds);
        return ReadAsync<IReadOnlyDictionary<string, ThreadEnds>>(
            db =>
            {
                var found = new Dictionary<string, ThreadEnds>(StringComparer.Ordinal);
                for (var start = 0; start < threadIds.Count; start += EndsChunk)
                {
                    var chunk = new List<string>(Math.Min(EndsChunk, threadIds.Count - start));
                    for (var index = start; index < Math.Min(start + EndsChunk, threadIds.Count); index++)
                    {
                        chunk.Add(threadIds[index]);
                    }

                    var arguments = new List<object?> { accountId.Value };
                    arguments.AddRange(chunk);
                    var rows = db.Query(
                        $"""
                        SELECT t.id AS thread_id, m.from_name AS from_name, m.from_email AS from_email, m.to_json AS to_json
                        FROM threads t JOIN messages m ON m.pk = (
                            SELECT m2.pk FROM messages m2 WHERE m2.thread_pk = t.pk ORDER BY m2.internal_date DESC, m2.pk DESC LIMIT 1
                        )
                        WHERE t.account_id = ? AND t.id IN ({Db.QuestionMarks(chunk.Count)})
                        """,
                        [.. arguments]);
                    foreach (var row in rows)
                    {
                        var fromEmail = row.StringOrNull("from_email");
                        var recipients = StoreJson.DecodeAddresses(row.StringOrNull("to_json"));
                        found[row.String("thread_id")] = new ThreadEnds(
                            fromEmail is null ? null : new EmailAddress(fromEmail, row.StringOrNull("from_name")),
                            recipients.Count > 0 ? recipients[0] : null);
                    }
                }

                return found;
            },
            cancellationToken);
    }

    /// <summary>One page of a mailbox, newest first. Pass the previous page's <c>NextCursor</c> to continue.</summary>
    public Task<ThreadPage> GetThreadsAsync(
        StoreMailbox mailbox, int limit = 50, MailboxCursor? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        return ReadAsync(db => FetchPage(db, mailbox, limit, after), cancellationToken);
    }

    internal static ThreadPage FetchPage(Db db, StoreMailbox mailbox, int limit, MailboxCursor? cursor)
    {
        var arguments = new List<object?>();
        string source;
        string sortColumn;
        string sortPk;
        ValueList<AccountId> accountsIn;
        string? extraCondition = null;
        var usesLabels = true;
        switch (mailbox)
        {
            case StoreMailbox.LabelBox box:
                accountsIn = [box.Account];
                source = "thread_labels tl JOIN threads t ON t.pk = tl.thread_pk";
                (sortColumn, sortPk) = ("tl.last_date", "tl.thread_pk");
                arguments.Add(box.LabelId);
                break;
            case StoreMailbox.UnifiedBox box:
                accountsIn = box.Accounts;
                source = "thread_labels tl JOIN threads t ON t.pk = tl.thread_pk";
                (sortColumn, sortPk) = ("tl.last_date", "tl.thread_pk");
                arguments.Add(box.LabelId);
                break;
            case StoreMailbox.AllMailBox box:
                accountsIn = [box.Account];
                source = "threads t";
                (sortColumn, sortPk) = ("t.last_date", "t.pk");
                usesLabels = false;
                // Gmail's All Mail leaves Spam and Trash out.
                extraCondition = "NOT EXISTS (SELECT 1 FROM thread_labels x WHERE x.thread_pk = t.pk AND x.label_id IN ('TRASH', 'SPAM'))";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mailbox));
        }

        if (accountsIn.Count == 0 || limit <= 0)
        {
            return new ThreadPage(ValueList<MailThread>.Empty, null);
        }

        var accountColumn = usesLabels ? "tl.account_id" : "t.account_id";
        var conditions = new List<string> { $"{accountColumn} IN ({Db.QuestionMarks(accountsIn.Count)})" };
        var all = new List<object?>();
        all.AddRange(accountsIn.Select(id => (object?)id.Value));
        if (usesLabels)
        {
            conditions.Add("tl.label_id = ?");
            all.AddRange(arguments);
        }

        if (extraCondition is not null)
        {
            conditions.Add(extraCondition);
        }

        if (cursor is { } position)
        {
            conditions.Add($"({sortColumn}, {sortPk}) < (?, ?)");
            all.Add(Ms(position.Date));
            all.Add(position.RowId);
        }

        all.Add(limit);
        var sql = $"""
            SELECT {ThreadColumns}, {sortColumn} AS sort_date FROM {source}
            WHERE {string.Join(" AND ", conditions)}
            ORDER BY {sortColumn} DESC, {sortPk} DESC LIMIT ?
            """;
        var rows = db.Query(sql, [.. all]);
        MailboxCursor? next = null;
        if (rows.Count == limit)
        {
            next = new MailboxCursor(Date(rows[^1].Int64("sort_date")), rows[^1].Int64("pk"));
        }

        return new ThreadPage([.. rows.Select(ThreadFrom)], next);
    }

    internal static MailThread? FetchThread(Db db, AccountId accountId, string id) =>
        db.QueryOne($"SELECT {ThreadColumns} FROM threads t WHERE t.account_id = ? AND t.id = ?", accountId.Value, id) is { } row
            ? ThreadFrom(row)
            : null;

    private static MailThread ThreadFrom(Row row)
    {
        var labels = row.StringOrNull("labels");
        return new MailThread(
            row.String("id"),
            new AccountId(row.String("account_id")),
            FromBitPattern(row.Int64OrNull("history_id")),
            row.String("subject"),
            row.String("snippet"),
            Date(row.Int64("first_date")),
            Date(row.Int64("last_date")),
            row.Int("message_count"),
            StoreJson.DecodeAddresses(row.String("participants_json")),
            row.Bool("has_attachments"),
            row.Int64OrNull("unread") is { } unread ? checked((int)unread) : 0,
            labels is null ? ValueList<string>.Empty : labels.Split('\u001F').Order(StringComparer.Ordinal).ToValueList());
    }

    // MARK: Counters

    /// <summary>Threads with unread messages, per label of the account.</summary>
    public Task<IReadOnlyDictionary<string, int>> GetUnreadCountsAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync(db => FetchUnreadCounts(db, accountId), cancellationToken);

    /// <summary>Threads with unread messages in <paramref name="labelId"/>, summed over <paramref name="accounts"/> (a unified mailbox badge).</summary>
    public Task<int> GetUnreadCountAsync(IReadOnlyList<AccountId> accounts, string labelId, CancellationToken cancellationToken = default) =>
        ReadAsync(db => FetchUnreadCount(db, accounts, labelId), cancellationToken);

    /// <summary>Unread thread count of <paramref name="labelId"/> for each account (the account bar badges).</summary>
    public Task<IReadOnlyDictionary<AccountId, int>> GetUnreadCountsByAccountAsync(string labelId, CancellationToken cancellationToken = default) =>
        ReadAsync(db => FetchUnreadByAccount(db, labelId), cancellationToken);

    internal static IReadOnlyDictionary<string, int> FetchUnreadCounts(Db db, AccountId accountId) =>
        db.Query(
                "SELECT label_id, COUNT(*) AS n FROM thread_labels WHERE account_id = ? AND unread_count > 0 GROUP BY label_id",
                accountId.Value)
            .ToDictionary(row => row.String("label_id"), row => row.Int("n"), StringComparer.Ordinal);

    internal static int FetchUnreadCount(Db db, IReadOnlyList<AccountId> accounts, string labelId)
    {
        if (accounts.Count == 0)
        {
            return 0;
        }

        var arguments = new List<object?> { labelId };
        arguments.AddRange(accounts.Select(id => (object?)id.Value));
        return (int)db.Scalar<long>(
            $"""
            SELECT COUNT(*) FROM thread_labels
            WHERE label_id = ? AND unread_count > 0 AND account_id IN ({Db.QuestionMarks(accounts.Count)})
            """,
            [.. arguments]);
    }

    internal static IReadOnlyDictionary<AccountId, int> FetchUnreadByAccount(Db db, string labelId) =>
        db.Query(
                "SELECT account_id, COUNT(*) AS n FROM thread_labels WHERE label_id = ? AND unread_count > 0 GROUP BY account_id",
                labelId)
            .ToDictionary(row => new AccountId(row.String("account_id")), row => row.Int("n"));

    // MARK: Observation

    /// <summary>
    /// The first <paramref name="limit"/> threads of a mailbox, re-emitted when they change. A change that leaves this list's value
    /// untouched (for instance, mail of another account) does not emit. The first value is the current one.
    /// </summary>
    public IAsyncEnumerable<IReadOnlyList<MailThread>> ObserveThreadsAsync(
        StoreMailbox mailbox, int limit = 50, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        return Observe<IReadOnlyList<MailThread>>(
            db => FetchPage(db, mailbox, limit, null).Threads,
            (left, right) => left.SequenceEqual(right),
            cancellationToken);
    }

    public IAsyncEnumerable<IReadOnlyDictionary<string, int>> ObserveUnreadCountsAsync(
        AccountId accountId, CancellationToken cancellationToken = default) =>
        Observe(db => FetchUnreadCounts(db, accountId), DictionariesEqual, cancellationToken);

    public IAsyncEnumerable<int> ObserveUnreadCountAsync(
        IReadOnlyList<AccountId> accounts, string labelId, CancellationToken cancellationToken = default) =>
        Observe(db => FetchUnreadCount(db, accounts, labelId), (left, right) => left == right, cancellationToken);

    public IAsyncEnumerable<IReadOnlyList<Account>> ObserveAccountsAsync(CancellationToken cancellationToken = default) =>
        Observe(FetchAccounts, (left, right) => left.SequenceEqual(right), cancellationToken);

    private static bool DictionariesEqual<TKey>(IReadOnlyDictionary<TKey, int> left, IReadOnlyDictionary<TKey, int> right)
        where TKey : notnull =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var other) && other == pair.Value);

    /// <summary>
    /// Emits <paramref name="fetch"/>'s value now and again after each commit that changes it. The wake-up is taken before the
    /// read, so a commit that lands in between is never missed.
    /// </summary>
    internal async IAsyncEnumerable<T> Observe<T>(
        Func<Db, T> fetch, Func<T, T, bool> equals, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var hasPrevious = false;
        T previous = default!;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var change = NextChange;
            var value = await ReadAsync(fetch, cancellationToken).ConfigureAwait(false);
            if (!hasPrevious || !equals(previous, value))
            {
                previous = value;
                hasPrevious = true;
                yield return value;
            }

            await change.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
