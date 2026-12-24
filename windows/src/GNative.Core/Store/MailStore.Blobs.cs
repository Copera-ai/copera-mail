using System.Globalization;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    // MARK: Writing

    /// <summary>Caches the body of a message (replacing the previous one of that format).</summary>
    public async Task StoreBodyAsync(
        AccountId accountId,
        string messageId,
        BodyFormat format,
        ReadOnlyMemory<byte> data,
        DateTimeOffset? fetchedAt = null,
        CancellationToken cancellationToken = default)
    {
        await WriteAsync(
            db =>
            {
                var pk = MessagePk(db, accountId, messageId);
                db.Execute("DELETE FROM bodies WHERE message_pk = ? AND format = ?", pk, format.Wire());
                var blob = PutBlob(db, $"body:{accountId.Value}:{messageId}:{format.Wire()}", data);
                db.Execute(
                    "INSERT INTO bodies (message_pk, format, blob_id, size, fetched_at) VALUES (?, ?, ?, ?, ?)",
                    pk, format.Wire(), blob, data.Length, Ms(fetchedAt ?? DateTimeOffset.UtcNow));
            },
            cancellationToken).ConfigureAwait(false);
        await PurgeTrashedBlobsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Caches the downloaded content of an attachment part.</summary>
    public async Task StoreAttachmentDataAsync(
        AccountId accountId, string messageId, string partId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        await WriteAsync(
            db =>
            {
                var pk = MessagePk(db, accountId, messageId);
                if (!db.Exists("SELECT EXISTS (SELECT 1 FROM attachments WHERE message_pk = ? AND part_id = ?)", pk, partId))
                {
                    throw StoreException.NotFound($"attachment {partId} of {messageId}");
                }

                // Drop the previous blob first (the trigger trashes it), then link the new one.
                db.Execute(
                    "DELETE FROM blobs WHERE id = (SELECT blob_id FROM attachments WHERE message_pk = ? AND part_id = ?)", pk, partId);
                var blob = PutBlob(db, $"att:{accountId.Value}:{messageId}:{partId}", data);
                db.Execute("UPDATE attachments SET blob_id = ? WHERE message_pk = ? AND part_id = ?", blob, pk, partId);
            },
            cancellationToken).ConfigureAwait(false);
        await PurgeTrashedBlobsAsync(cancellationToken).ConfigureAwait(false);
    }

    private static long MessagePk(Db db, AccountId accountId, string messageId) =>
        db.Scalar<long?>("SELECT pk FROM messages WHERE account_id = ? AND id = ?", accountId.Value, messageId)
        ?? throw StoreException.NotFound($"message {messageId}");

    /// <summary>Inserts the blob row and writes its file. If the write fails the transaction rolls back.</summary>
    private long PutBlob(Db db, string key, ReadOnlyMemory<byte> data)
    {
        db.Execute("DELETE FROM blobs WHERE key = ?", key);
        db.Execute(
            """
            INSERT INTO blobs (key, size, last_access, created_at)
            VALUES (?, ?, (SELECT COALESCE(MAX(last_access), 0) + 1 FROM blobs), ?)
            """,
            key, data.Length, Ms(DateTimeOffset.UtcNow));
        var id = db.LastInsertRowId;
        try
        {
            WriteAtomically(BlobPath(id), data.Span);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw StoreException.BlobIo($"write {id}: {exception.Message}");
        }

        return id;
    }

    internal string BlobPath(long id) => Path.Combine(BlobDirectory, id.ToString(CultureInfo.InvariantCulture));

    private static void WriteAtomically(string path, ReadOnlySpan<byte> data)
    {
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, data);
        File.Move(temporary, path, overwrite: true);
    }

    // MARK: Reading

    /// <summary>The cached body, or null when it was never fetched or the cache evicted it.</summary>
    public Task<byte[]?> GetBodyAsync(AccountId accountId, string messageId, BodyFormat format, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db => db.Scalar<long?>(
                """
                SELECT b.blob_id FROM bodies b JOIN messages m ON m.pk = b.message_pk
                WHERE m.account_id = ? AND m.id = ? AND b.format = ?
                """,
                accountId.Value, messageId, format.Wire()) is { } id
                ? ReadBlob(db, id)
                : null,
            cancellationToken);

    public Task<byte[]?> GetAttachmentDataAsync(
        AccountId accountId, string messageId, string partId, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db => db.Scalar<long?>(
                """
                SELECT a.blob_id FROM attachments a JOIN messages m ON m.pk = a.message_pk
                WHERE m.account_id = ? AND m.id = ? AND a.part_id = ?
                """,
                accountId.Value, messageId, partId) is { } id
                ? ReadBlob(db, id)
                : null,
            cancellationToken);

    /// <summary>Reads a blob file and bumps its LRU tick. A missing file drops the stale row (the body becomes "not available").</summary>
    private byte[]? ReadBlob(Db db, long id)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(BlobPath(id));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            db.Execute("DELETE FROM blobs WHERE id = ?", id);
            return null;
        }

        db.Execute("UPDATE blobs SET last_access = (SELECT MAX(last_access) + 1 FROM blobs) WHERE id = ?", id);
        return data;
    }

    // MARK: Cleanup

    public Task<long> GetBlobBytesAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(db => db.Scalar<long>("SELECT COALESCE(SUM(size), 0) FROM blobs"), cancellationToken);

    /// <summary>
    /// Evicts least-recently-used blobs until the cache fits <paramref name="maxBytes"/>. Bodies and attachment content go back to
    /// "not downloaded"; the messages stay. Returns how many blobs were evicted.
    /// </summary>
    public async Task<int> EvictBlobsAsync(long maxBytes, CancellationToken cancellationToken = default)
    {
        var evicted = await WriteAsync(
            db =>
            {
                var total = db.Scalar<long>("SELECT COALESCE(SUM(size), 0) FROM blobs");
                var count = 0;
                foreach (var row in db.Query("SELECT id, size FROM blobs ORDER BY last_access, id"))
                {
                    if (total <= maxBytes)
                    {
                        break;
                    }

                    db.Execute("DELETE FROM blobs WHERE id = ?", row.Int64("id"));
                    total -= row.Int64("size");
                    count++;
                }

                return count;
            },
            cancellationToken).ConfigureAwait(false);
        await PurgeBlobTrashAsync(cancellationToken).ConfigureAwait(false);
        return evicted;
    }

    /// <summary>
    /// The cheap half of <see cref="PurgeBlobTrashAsync"/>, run after every ordinary write: unlinks the files of the blobs that
    /// write deleted. It reads only the trash list (listing the blob folder after every stored body made a page load cost thousands
    /// of directory scans inside write transactions).
    /// </summary>
    public Task PurgeTrashedBlobsAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(db => UnlinkTrash(db), cancellationToken);

    /// <summary>
    /// Unlinks the files of deleted blobs (after the commit that deleted them), then clears the trash list. Also removes files no blob
    /// row points to (leftovers of a crash). Runs as a write so no half-written blob can be mistaken for an orphan.
    /// </summary>
    public Task PurgeBlobTrashAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                UnlinkTrash(db);
                var live = db.Int64s("SELECT id FROM blobs").Select(id => id.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
                if (!Directory.Exists(BlobDirectory))
                {
                    return;
                }

                foreach (var file in Directory.EnumerateFiles(BlobDirectory))
                {
                    if (!live.Contains(Path.GetFileName(file)))
                    {
                        TryDelete(file);
                    }
                }
            },
            cancellationToken);

    private void UnlinkTrash(Db db)
    {
        foreach (var id in db.Int64s("SELECT id FROM blob_trash"))
        {
            TryDelete(BlobPath(id));
        }

        db.Execute("DELETE FROM blob_trash");
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file another process still holds is picked up by the next full purge.
        }
    }
}
