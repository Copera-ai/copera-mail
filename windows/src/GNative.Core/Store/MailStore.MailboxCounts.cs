using GNative.Core.Mail;

namespace GNative.Core.Store;

/// <summary>
/// The exact size of one mailbox or label as the server reports it (IMAP STATUS MESSAGES and UNSEEN), in messages. The same shape carries a
/// signed local adjustment (see <see cref="MailStore.AdjustMailboxCountsAsync"/>).
/// </summary>
public readonly record struct MailboxCount(int Messages, int Unread);

public sealed partial class MailStore
{
    /// <summary>Key of All Mail in <c>mailbox_counts</c> (it has no system label id).</summary>
    public const string AllMailCountKey = "ALL_MAIL";

    /// <summary>The stored counts of the account, by label id (system label ids, <see cref="AllMailCountKey"/>, or a user label's id).</summary>
    public Task<IReadOnlyDictionary<string, MailboxCount>> GetMailboxCountsAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyDictionary<string, MailboxCount>>(
            db => db.Query("SELECT label_id, messages, unread FROM mailbox_counts WHERE account_id = ?", accountId.Value)
                .ToDictionary(row => row.String("label_id"), row => new MailboxCount(row.Int("messages"), row.Int("unread")), StringComparer.Ordinal),
            cancellationToken);

    /// <summary>Replaces the stored counts of the keys in <paramref name="counts"/> with the server's numbers. Returns whether anything changed.</summary>
    public Task<bool> SetMailboxCountsAsync(
        AccountId accountId,
        IReadOnlyDictionary<string, MailboxCount> counts,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(counts);
        if (counts.Count == 0)
        {
            return Task.FromResult(false);
        }

        return WriteAsync(
            db =>
            {
                var changed = false;
                foreach (var (label, count) in counts)
                {
                    var old = db.QueryOne("SELECT messages, unread FROM mailbox_counts WHERE account_id = ? AND label_id = ?", accountId.Value, label);
                    if (old is not null && old.Int("messages") == count.Messages && old.Int("unread") == count.Unread)
                    {
                        continue;
                    }

                    db.Execute(
                        """
                        INSERT INTO mailbox_counts (account_id, label_id, messages, unread, updated_at) VALUES (?, ?, ?, ?, ?)
                        ON CONFLICT (account_id, label_id) DO UPDATE SET
                            messages = excluded.messages, unread = excluded.unread, updated_at = excluded.updated_at
                        """,
                        accountId.Value, label, count.Messages, count.Unread, Ms(now));
                    changed = true;
                }

                return changed;
            },
            cancellationToken);
    }

    /// <summary>
    /// Adds a signed delta to the stored counts (a local edit before the next STATUS). Labels with no stored count are left alone: there is
    /// nothing to adjust until the server has answered once. Results never go below zero. Returns whether anything changed.
    /// </summary>
    public Task<bool> AdjustMailboxCountsAsync(
        AccountId accountId,
        IReadOnlyDictionary<string, MailboxCount> deltas,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        var nonZero = deltas.Where(pair => pair.Value.Messages != 0 || pair.Value.Unread != 0).ToList();
        if (nonZero.Count == 0)
        {
            return Task.FromResult(false);
        }

        return WriteAsync(
            db =>
            {
                var changed = false;
                foreach (var (label, delta) in nonZero)
                {
                    db.Execute(
                        """
                        UPDATE mailbox_counts SET messages = MAX(0, messages + ?), unread = MAX(0, unread + ?)
                        WHERE account_id = ? AND label_id = ?
                        """,
                        delta.Messages, delta.Unread, accountId.Value, label);
                    if (db.ChangesCount > 0)
                    {
                        changed = true;
                    }
                }

                return changed;
            },
            cancellationToken);
    }
}
