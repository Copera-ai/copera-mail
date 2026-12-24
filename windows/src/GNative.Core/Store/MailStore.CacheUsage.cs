using GNative.Core.Mail;

namespace GNative.Core.Store;

/// <summary>
/// What one account takes on disk. <see cref="DatabaseBytes"/> is an estimate (the text of its threads and messages plus a fixed cost
/// per row): SQLite does not keep sizes per owner.
/// </summary>
public sealed record AccountCacheUsage(AccountId AccountId, long BlobBytes, long DatabaseBytes)
{
    public long TotalBytes => BlobBytes + DatabaseBytes;
}

public sealed partial class MailStore
{
    private const long RowOverhead = 64;

    /// <summary>The cache use of every account, in account order (the Advanced panel's bars).</summary>
    public Task<IReadOnlyList<AccountCacheUsage>> GetCacheUsageAsync(CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<AccountCacheUsage>>(
            db => [.. db.Strings("SELECT id FROM accounts ORDER BY position, created_at").Select(id => FetchCacheUsage(db, new AccountId(id)))],
            cancellationToken);

    public Task<AccountCacheUsage> GetCacheUsageAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync(db => FetchCacheUsage(db, accountId), cancellationToken);

    internal static AccountCacheUsage FetchCacheUsage(Db db, AccountId accountId)
    {
        var id = accountId.Value;
        // Blob keys start with "body:<account>:" or "att:<account>:"; compare the prefix as text, not as a LIKE pattern.
        var blobs = db.Scalar<long>(
            """
            SELECT COALESCE(SUM(size), 0) FROM blobs
            WHERE substr(key, 1, length(?)) = ? OR substr(key, 1, length(?)) = ?
            """,
            $"body:{id}:", $"body:{id}:", $"att:{id}:", $"att:{id}:");
        var messages = db.QueryOne(
            """
            SELECT COUNT(*) AS n, COALESCE(SUM(length(subject) + length(snippet) + COALESCE(length(from_name), 0) + COALESCE(length(from_email), 0)
                + length(to_json) + length(cc_json) + length(bcc_json) + length(references_json)), 0) AS bytes
            FROM messages WHERE account_id = ?
            """,
            id);
        var threads = db.QueryOne(
            """
            SELECT COUNT(*) AS n, COALESCE(SUM(length(subject) + length(snippet) + length(participants_json)), 0) AS bytes
            FROM threads WHERE account_id = ?
            """,
            id);
        var rows = (messages?.Int64("n") ?? 0) + (threads?.Int64("n") ?? 0);
        var text = (messages?.Int64("bytes") ?? 0) + (threads?.Int64("bytes") ?? 0);
        return new AccountCacheUsage(accountId, blobs, text + (rows * RowOverhead));
    }
}
