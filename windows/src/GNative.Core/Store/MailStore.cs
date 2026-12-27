using GNative.Core.Mail;
using Microsoft.Data.Sqlite;

namespace GNative.Core.Store;

/// <summary>
/// The local mail database: accounts, mail, search, journal, outbox and the rest, over SQLite (WAL, FTS5) with the same schema as
/// the Mac app.
///
/// Every method is async: the work runs on a pool thread under a gate, never on the caller. Writes are serialised on one
/// connection (one transaction each); reads of an on-disk store use their own connections, so a long write does not stall the UI.
/// An in-memory store (tests) has a single connection and serialises everything.
/// </summary>
public sealed partial class MailStore : IDisposable
{
    private const int MaxReaders = 4;

    /// <summary>How long a call waits for its turn on the database before giving up.</summary>
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _readGate = new(MaxReaders, MaxReaders);
    private readonly Db _writer;
    private readonly string? _readerConnectionString;
    private readonly Stack<Db> _idleReaders = new();
    private readonly bool _removesBlobDirectoryOnDispose;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    private MailStore(Db writer, string? readerConnectionString, string blobDirectory, bool removesBlobDirectoryOnDispose)
    {
        _writer = writer;
        _readerConnectionString = readerConnectionString;
        BlobDirectory = blobDirectory;
        _removesBlobDirectoryOnDispose = removesBlobDirectoryOnDispose;
        Directory.CreateDirectory(blobDirectory);
        Schema.Migrate(_writer);
    }

    /// <summary>Where the cached bodies and attachments live (one file per blob, named after its id).</summary>
    internal string BlobDirectory { get; }

    /// <summary>
    /// Opens (creating if needed) a WAL database at <paramref name="path"/>. Blobs live in a <c>blobs</c> folder beside it unless
    /// <paramref name="blobDirectory"/> says otherwise.
    /// </summary>
    public static MailStore Open(string path, string? blobDirectory = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            ForeignKeys = true,
        }.ToString();
        DiscardOutdatedDatabase(path, blobDirectory ?? Path.Combine(directory, "blobs"));
        var writer = OpenConnection(connectionString);
        try
        {
            // WAL: readers never block the writer. NORMAL is the supported pairing (a power cut may lose the last commit, never corrupt).
            writer.Execute("PRAGMA journal_mode = WAL");
            writer.Execute("PRAGMA synchronous = NORMAL");
            return new MailStore(writer, connectionString, blobDirectory ?? Path.Combine(directory, "blobs"), removesBlobDirectoryOnDispose: false);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Big-bang reset: a database file made by an older build (its <c>user_version</c> is not <see cref="Schema.Version"/>) is deleted with
    /// its WAL files and blob cache; <see cref="Open"/> then creates the current schema. There is no migration code.
    /// </summary>
    private static void DiscardOutdatedDatabase(string path, string blobDirectory)
    {
        if (!File.Exists(path))
        {
            return;
        }

        int version;
        using (var probe = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            probe.Open();
            using var command = probe.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            version = Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        if (version == Schema.Version)
        {
            return;
        }

        foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            if (File.Exists(path + suffix))
            {
                File.Delete(path + suffix);
            }
        }

        if (Directory.Exists(blobDirectory))
        {
            Directory.Delete(blobDirectory, recursive: true);
        }
    }

    /// <summary>An in-memory database for tests; blobs go to <paramref name="blobDirectory"/> or a fresh temp folder (removed on dispose).</summary>
    public static MailStore InMemory(string? blobDirectory = null)
    {
        var directory = blobDirectory ?? Path.Combine(Path.GetTempPath(), "copera-mail-blobs-" + Guid.NewGuid().ToString("N"));
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = ":memory:",
            Pooling = false,
            ForeignKeys = true,
        }.ToString();
        var writer = OpenConnection(connectionString);
        try
        {
            return new MailStore(writer, readerConnectionString: null, directory, removesBlobDirectoryOnDispose: blobDirectory is null);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    /// <summary>A temporary on-disk WAL database (for tests that need real connections). Returns the store and its root folder.</summary>
    public static (MailStore Store, string Root) Temporary()
    {
        var root = Path.Combine(Path.GetTempPath(), "copera-mail-store-" + Guid.NewGuid().ToString("N"));
        return (Open(Path.Combine(root, "mail.sqlite")), root);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_idleReaders)
        {
            while (_idleReaders.Count > 0)
            {
                _idleReaders.Pop().Dispose();
            }
        }

        _writer.Dispose();
        _writeGate.Dispose();
        _readGate.Dispose();
        if (_removesBlobDirectoryOnDispose)
        {
            try
            {
                Directory.Delete(BlobDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A throwaway folder (tests): leaving it behind is harmless.
            }
        }
    }

    // MARK: Gates

    /// <summary>Runs <paramref name="work"/> in one write transaction; observers are woken after the commit.</summary>
    internal async Task<T> WriteAsync<T>(Func<Db, T> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!await _writeGate.WaitAsync(GateTimeout, cancellationToken).ConfigureAwait(false))
        {
            throw new TimeoutException("The database stayed busy for too long.");
        }

        try
        {
            return await Task.Run(
                () =>
                {
                    _writer.Execute("BEGIN IMMEDIATE");
                    try
                    {
                        var result = work(_writer);
                        _writer.Execute("COMMIT");
                        return result;
                    }
                    catch
                    {
                        RollbackQuietly();
                        throw;
                    }
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
            Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        }
    }

    internal Task WriteAsync(Action<Db> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return WriteAsync(
            db =>
            {
                work(db);
                return true;
            },
            cancellationToken);
    }

    /// <summary>Runs <paramref name="work"/> on a consistent snapshot.</summary>
    internal async Task<T> ReadAsync<T>(Func<Db, T> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_readerConnectionString is null)
        {
            // One connection serves the in-memory store: reads wait for their turn like writes do.
            if (!await _writeGate.WaitAsync(GateTimeout, cancellationToken).ConfigureAwait(false))
            {
                throw new TimeoutException("The database stayed busy for too long.");
            }

            try
            {
                return await Task.Run(() => Snapshot(_writer, work), CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        if (!await _readGate.WaitAsync(GateTimeout, cancellationToken).ConfigureAwait(false))
        {
            throw new TimeoutException("The database stayed busy for too long.");
        }

        try
        {
            return await Task.Run(
                () =>
                {
                    var reader = RentReader();
                    try
                    {
                        return Snapshot(reader, work);
                    }
                    finally
                    {
                        ReturnReader(reader);
                    }
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _readGate.Release();
        }
    }

    internal static T Snapshot<T>(Db db, Func<Db, T> work)
    {
        db.Execute("BEGIN");
        try
        {
            return work(db);
        }
        finally
        {
            RollbackQuietly(db);
        }
    }

    private static Db OpenConnection(string connectionString)
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            var db = new Db(connection);
            db.Execute("PRAGMA busy_timeout = 5000");
            return db;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private Db RentReader()
    {
        lock (_idleReaders)
        {
            if (_idleReaders.Count > 0)
            {
                return _idleReaders.Pop();
            }
        }

        var reader = OpenConnection(_readerConnectionString!);
        reader.Execute("PRAGMA query_only = ON");
        return reader;
    }

    private void ReturnReader(Db reader)
    {
        lock (_idleReaders)
        {
            if (!_disposed)
            {
                _idleReaders.Push(reader);
                return;
            }
        }

        reader.Dispose();
    }

    private void RollbackQuietly() => RollbackQuietly(_writer);

    private static void RollbackQuietly(Db db)
    {
        try
        {
            db.Execute("ROLLBACK");
        }
        catch (SqliteException)
        {
            // The transaction already ended (an error that SQLite rolled back by itself).
        }
    }

    /// <summary>A task that completes the next time a write commits.</summary>
    internal Task NextChange => Volatile.Read(ref _changed).Task;

    // MARK: Helpers

    internal static long Ms(DateTimeOffset date) =>
        (long)Math.Round((date.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerMillisecond, MidpointRounding.AwayFromZero);

    internal static DateTimeOffset Date(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);

    internal static long? Ms(DateTimeOffset? date) => date is { } value ? Ms(value) : null;

    internal static long BitPattern(ulong value) => unchecked((long)value);

    internal static ulong? FromBitPattern(long? value) => value is { } stored ? unchecked((ulong)stored) : null;

    internal static void RequireAccount(Db db, AccountId id)
    {
        if (!db.Exists("SELECT EXISTS (SELECT 1 FROM accounts WHERE id = ?)", id.Value))
        {
            throw StoreException.AccountNotFound(id);
        }
    }
}
