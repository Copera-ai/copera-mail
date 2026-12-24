using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    // MARK: Recording

    /// <summary>
    /// Applies <paramref name="changes"/> to the local store now and records what actually changed as a pending journal entry.
    /// Returns null when nothing changed (everything was already in effect): no entry is written.
    /// </summary>
    public Task<MailOperation?> RecordAsync(
        AccountId accountId,
        OperationKind kind,
        IReadOnlyList<OperationChange> changes,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                var effective = ApplyLabelChanges(db, accountId, changes);
                if (effective.Count == 0)
                {
                    return null;
                }

                var stamp = now ?? DateTimeOffset.UtcNow;
                return InsertOperation(db, new MailOperation(0, accountId, kind, effective.ToValueList(), createdAt: stamp, updatedAt: stamp));
            },
            cancellationToken);
    }

    /// <summary>Inserts a pending entry (its id is ignored) and returns it with its row id.</summary>
    private static MailOperation InsertOperation(Db db, MailOperation entry)
    {
        db.Execute(
            """
            INSERT INTO operations (account_id, kind, changes_json, status, inverse_of, created_at, updated_at)
            VALUES (?, ?, ?, 'pending', ?, ?, ?)
            """,
            entry.AccountId.Value, entry.Kind.RawValue, StoreJson.Encode(entry.Changes), entry.InverseOf, Ms(entry.CreatedAt), Ms(entry.UpdatedAt));
        return entry with { Id = db.LastInsertRowId };
    }

    // MARK: Undo

    /// <summary>
    /// Undoes an entry (the undo shortcut). A still-pending entry never reached Gmail: it is cancelled and its local effect
    /// reverted, and the entry is returned (status <c>Cancelled</c>). An entry already sent gets an inverse entry, which is returned
    /// and goes through the queue. Null when the inverse had nothing left to change.
    /// </summary>
    public Task<MailOperation?> UndoAsync(long operationId, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                var original = FetchOperation(db, operationId) ?? throw StoreException.NotFound($"operation {operationId}");
                if (original.IsUndone || original.Status is OperationStatus.Reverted or OperationStatus.Cancelled)
                {
                    throw StoreException.InvalidState($"operation {operationId} cannot be undone");
                }

                var stamp = now ?? DateTimeOffset.UtcNow;
                var inverse = ApplyLabelChanges(db, original.AccountId, [.. original.Changes.Select(change => change.Inverted)]);
                db.Execute("UPDATE operations SET undone = 1, updated_at = ? WHERE id = ?", Ms(stamp), operationId);
                if (original.Status == OperationStatus.Pending)
                {
                    db.Execute("UPDATE operations SET status = 'cancelled' WHERE id = ?", operationId);
                    return FetchOperation(db, operationId);
                }

                if (inverse.Count == 0)
                {
                    return null;
                }

                return InsertOperation(
                    db,
                    new MailOperation(
                        0, original.AccountId, original.Kind, inverse.ToValueList(), inverseOf: operationId, createdAt: stamp, updatedAt: stamp));
            },
            cancellationToken);

    // MARK: Queue

    public Task MarkInFlightAsync(long operationId, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        SetStatusAsync(operationId, ["pending"], OperationStatus.InFlight, now, cancellationToken);

    public Task MarkAppliedAsync(long operationId, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        SetStatusAsync(operationId, ["pending", "in_flight"], OperationStatus.Applied, now, cancellationToken);

    /// <summary>A replay failed. <c>giveUp: false</c> puts it back in the queue (one more attempt); <c>giveUp: true</c> reverts its local effect.</summary>
    public Task MarkOperationFailedAsync(
        long operationId, string error, bool giveUp, DateTimeOffset? now = null, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                var operation = FetchOperation(db, operationId) ?? throw StoreException.NotFound($"operation {operationId}");
                var stamp = Ms(now ?? DateTimeOffset.UtcNow);
                if (giveUp)
                {
                    if (!operation.IsUndone)
                    {
                        ApplyLabelChanges(db, operation.AccountId, [.. operation.Changes.Select(change => change.Inverted)]);
                    }

                    db.Execute(
                        "UPDATE operations SET status = 'reverted', attempts = attempts + 1, last_error = ?, updated_at = ? WHERE id = ?",
                        error, stamp, operationId);
                }
                else
                {
                    db.Execute(
                        "UPDATE operations SET status = 'pending', attempts = attempts + 1, last_error = ?, updated_at = ? WHERE id = ?",
                        error, stamp, operationId);
                }
            },
            cancellationToken);

    private Task SetStatusAsync(
        long id, string[] allowed, OperationStatus status, DateTimeOffset? now, CancellationToken cancellationToken) =>
        WriteAsync(
            db =>
            {
                object?[] arguments = [status.Wire(), Ms(now ?? DateTimeOffset.UtcNow), id, .. allowed];
                db.Execute(
                    $"UPDATE operations SET status = ?, updated_at = ? WHERE id = ? AND status IN ({Db.QuestionMarks(allowed.Length)})",
                    arguments);
                if (db.ChangesCount == 0)
                {
                    throw StoreException.InvalidState($"operation {id} is not in a state that allows this");
                }
            },
            cancellationToken);

    /// <summary>After a crash: entries left <c>in_flight</c> go back to <c>pending</c> (the replay is idempotent).</summary>
    public Task RecoverInFlightOperationsAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("UPDATE operations SET status = 'pending' WHERE status = 'in_flight'"), cancellationToken);

    /// <summary>Entries waiting to be replayed to Gmail, oldest first.</summary>
    public Task<IReadOnlyList<MailOperation>> GetPendingOperationsAsync(AccountId? accountId = null, CancellationToken cancellationToken = default) =>
        ReadAsync<IReadOnlyList<MailOperation>>(
            db => [.. db.Query("SELECT * FROM operations WHERE status = 'pending' ORDER BY id")
                .Select(OperationFrom)
                .Where(operation => accountId is null || operation.AccountId == accountId)],
            cancellationToken);

    public Task<MailOperation?> GetOperationAsync(long id, CancellationToken cancellationToken = default) =>
        ReadAsync(db => FetchOperation(db, id), cancellationToken);

    /// <summary>The entry the undo shortcut would undo: the newest one of the account that is neither undone nor an inverse.</summary>
    public Task<MailOperation?> GetLatestUndoableOperationAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.QueryOne(
                """
                SELECT * FROM operations WHERE account_id = ? AND undone = 0 AND inverse_of IS NULL
                AND status IN ('pending', 'in_flight', 'applied') ORDER BY id DESC LIMIT 1
                """,
                accountId.Value) is { } row
                ? OperationFrom(row)
                : null,
            cancellationToken);

    /// <summary>Deletes finished entries (applied, reverted, cancelled) last touched before <paramref name="date"/>.</summary>
    public Task<int> PruneJournalAsync(DateTimeOffset date, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                db.Execute(
                    "DELETE FROM operations WHERE status IN ('applied', 'reverted', 'cancelled') AND updated_at < ?", Ms(date));
                return db.ChangesCount;
            },
            cancellationToken);

    private static MailOperation? FetchOperation(Db db, long id) =>
        db.QueryOne("SELECT * FROM operations WHERE id = ?", id) is { } row ? OperationFrom(row) : null;

    private static MailOperation OperationFrom(Row row) =>
        new(
            row.Int64("id"),
            new AccountId(row.String("account_id")),
            new OperationKind(row.String("kind")),
            StoreJson.DecodeChanges(row.String("changes_json")),
            OperationStatusWire.Parse(row.String("status")),
            row.Int("attempts"),
            row.StringOrNull("last_error"),
            row.Int64OrNull("inverse_of"),
            row.Bool("undone"),
            Date(row.Int64("created_at")),
            Date(row.Int64("updated_at")));
}
