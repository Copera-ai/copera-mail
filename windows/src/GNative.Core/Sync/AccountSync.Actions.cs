using GNative.Core.Gmail;
using GNative.Core.Model;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    // MARK: Local actions (optimistic)

    /// <summary>
    /// Applies a label change to every message of the threads in the store now, journals it, and queues the upload. Returns the journal
    /// entry (what Undo needs), or <c>null</c> when nothing changed.
    /// </summary>
    public async Task<MailOperation?> PerformAsync(
        OperationKind kind,
        IReadOnlyList<string> threads,
        IReadOnlyList<string>? add = null,
        IReadOnlyList<string>? remove = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(threads);
        var addLabels = (add ?? []).ToValueList();
        var removeLabels = (remove ?? []).ToValueList();
        var changes = new List<OperationChange>();
        foreach (var thread in threads)
        {
            foreach (var id in await Store.GetMessageIdsAsync(AccountId, thread, cancellationToken).ConfigureAwait(false))
            {
                changes.Add(new OperationChange(id, addLabels, removeLabels));
            }
        }

        if (await Store.RecordAsync(AccountId, kind, changes, Clock.Now(), cancellationToken).ConfigureAwait(false) is not { } operation)
        {
            return null;
        }

        Emit(new SyncEventKind.ThreadsChanged(threads.ToValueList()));
        Wake();
        return operation;
    }

    public Task<MailOperation?> ArchiveAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.Archive, threads, remove: [SystemLabel.Inbox], cancellationToken: cancellationToken);

    public Task<MailOperation?> TrashAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.Trash, threads, add: [SystemLabel.Trash], remove: [SystemLabel.Inbox], cancellationToken: cancellationToken);

    public Task<MailOperation?> ReportSpamAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.Spam, threads, add: [SystemLabel.Spam], remove: [SystemLabel.Inbox], cancellationToken: cancellationToken);

    public Task<MailOperation?> MarkReadAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.MarkRead, threads, remove: [SystemLabel.Unread], cancellationToken: cancellationToken);

    public Task<MailOperation?> MarkUnreadAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.MarkUnread, threads, add: [SystemLabel.Unread], cancellationToken: cancellationToken);

    public Task<MailOperation?> StarAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.Star, threads, add: [SystemLabel.Starred], cancellationToken: cancellationToken);

    public Task<MailOperation?> UnstarAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.Unstar, threads, remove: [SystemLabel.Starred], cancellationToken: cancellationToken);

    /// <summary>Moves threads out of <paramref name="from"/> (the Inbox by default; <c>null</c> keeps every label) into the label.</summary>
    public Task<MailOperation?> MoveAsync(
        IReadOnlyList<string> threads,
        string toLabelId,
        string? from = SystemLabel.Inbox,
        CancellationToken cancellationToken = default) =>
        PerformAsync(OperationKind.Move, threads, add: [toLabelId], remove: from is null ? [] : [from], cancellationToken: cancellationToken);

    // MARK: Undo

    /// <summary>
    /// Undoes a journal entry. One still waiting never reaches Gmail; one already sent gets an inverse entry that is queued. Undoing a
    /// snooze cancels it. Returns the entry the undo produced (<c>null</c> if nothing was left to change).
    /// </summary>
    public async Task<MailOperation?> UndoAsync(long operationId, CancellationToken cancellationToken = default)
    {
        var original = await Store.GetOperationAsync(operationId, cancellationToken).ConfigureAwait(false);
        var result = await Store.UndoAsync(operationId, Clock.Now(), cancellationToken).ConfigureAwait(false);
        foreach (var snooze in await Store.GetSnoozesAsync(AccountId, cancellationToken).ConfigureAwait(false))
        {
            if (snooze.OperationId == operationId)
            {
                await Store.RemoveSnoozeAsync(AccountId, snooze.ThreadId, cancellationToken).ConfigureAwait(false);
            }
        }

        await AnnounceAsync(original?.Changes ?? ValueList<OperationChange>.Empty, cancellationToken).ConfigureAwait(false);
        Wake();
        return result;
    }

    /// <summary>Ctrl+Z: undoes the newest undoable action of this account.</summary>
    public async Task<MailOperation?> UndoLastAsync(CancellationToken cancellationToken = default)
    {
        if (await Store.GetLatestUndoableOperationAsync(AccountId, cancellationToken).ConfigureAwait(false) is not { } latest)
        {
            return null;
        }

        return await UndoAsync(latest.Id, cancellationToken).ConfigureAwait(false);
    }

    private async Task AnnounceAsync(IEnumerable<OperationChange> changes, CancellationToken cancellationToken)
    {
        var threads = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (await Store.GetMessageAsync(AccountId, change.MessageId, cancellationToken).ConfigureAwait(false) is { } message)
            {
                threads.Add(message.ThreadId);
            }
        }

        if (threads.Count > 0)
        {
            Emit(new SyncEventKind.ThreadsChanged(threads.ToValueList()));
        }
    }

    // MARK: Upload

    /// <summary>
    /// Replays queued actions to Gmail in order, one <c>batchModify</c> per distinct label change. Entries younger than the flush delay
    /// wait (unless <paramref name="force"/>). A transient failure keeps the entry and stops the pass (order matters); a definitive one
    /// reverts it locally and emits <see cref="SyncEventKind.ActionFailed"/>.
    /// </summary>
    internal async Task FlushOperationsAsync(bool force, CancellationToken cancellationToken)
    {
        if (await BestEffort.TryAsync(() => Store.GetPendingOperationsAsync(AccountId, cancellationToken)).ConfigureAwait(false) is not { } queued)
        {
            return;
        }

        if (queued.Count == 0)
        {
            // Nothing is waiting: a failure count left from an action that is gone (undone, reverted) would only slow the next cycle down.
            SetFlushFailures(0);
            return;
        }

        var now = Clock.Now();
        foreach (var operation in queued)
        {
            if (!force && now - operation.CreatedAt < Config.FlushDelay)
            {
                continue;
            }

            try
            {
                await Store.MarkInFlightAsync(operation.Id, now, cancellationToken).ConfigureAwait(false);
                await UploadAsync(operation, cancellationToken).ConfigureAwait(false);
                await Store.MarkAppliedAsync(operation.Id, Clock.Now(), cancellationToken).ConfigureAwait(false);
                SetFlushFailures(0);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (await HandleFlushFailureAsync(error, operation, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
    }

    private void SetFlushFailures(int value)
    {
        lock (_gate)
        {
            _flushFailures = value;
        }
    }

    private async Task UploadAsync(MailOperation operation, CancellationToken cancellationToken)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, (ModifyLabels Change, List<string> Ids)>();
        foreach (var change in operation.Changes.Where(change => !change.IsEmpty))
        {
            var key = string.Join('\u0001', change.Add.Order(StringComparer.Ordinal)) + "|" + string.Join('\u0001', change.Remove.Order(StringComparer.Ordinal));
            if (!groups.TryGetValue(key, out var group))
            {
                group = (ModifyLabels.Of(change.Add, change.Remove), []);
                groups[key] = group;
                order.Add(key);
            }

            group.Ids.Add(change.MessageId);
        }

        foreach (var key in order)
        {
            var (change, ids) = groups[key];
            for (var start = 0; start < ids.Count; start += 1_000)
            {
                await Client.BatchModifyMessagesAsync(ids.GetRange(start, Math.Min(1_000, ids.Count - start)), change, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Returns true when the pass must stop.</summary>
    private async Task<bool> HandleFlushFailureAsync(Exception error, MailOperation operation, CancellationToken cancellationToken)
    {
        var failure = SyncFailure.From(error);
        switch (failure)
        {
            case SyncFailure.LoginExpired:
                await BestEffort.TryAsync(() => Store.MarkOperationFailedAsync(operation.Id, failure.Message, giveUp: false, Clock.Now(), cancellationToken)).ConfigureAwait(false);
                SetStatus(new AccountSyncStatus.LoginExpired());
                return true;
            case SyncFailure.Offline or SyncFailure.RateLimited or SyncFailure.Transient:
                var exhausted = operation.Attempts + 1 >= Config.MaxActionAttempts;
                await BestEffort.TryAsync(() => Store.MarkOperationFailedAsync(operation.Id, failure.Message, exhausted, Clock.Now(), cancellationToken)).ConfigureAwait(false);
                if (exhausted)
                {
                    await ReportRevertedAsync(operation, failure.Message, cancellationToken).ConfigureAwait(false);
                    return false;
                }

                lock (_gate)
                {
                    _flushFailures++;
                }

                if (failure is SyncFailure.Offline)
                {
                    SetStatus(new AccountSyncStatus.Offline(LastSync));
                }

                return true;
            default:
                await BestEffort.TryAsync(() => Store.MarkOperationFailedAsync(operation.Id, failure.Message, giveUp: true, Clock.Now(), cancellationToken)).ConfigureAwait(false);
                await ReportRevertedAsync(operation, failure.Message, cancellationToken).ConfigureAwait(false);
                return false;
        }
    }

    private async Task ReportRevertedAsync(MailOperation operation, string message, CancellationToken cancellationToken)
    {
        Emit(new SyncEventKind.ActionFailed(operation.Id, operation.Kind, message));
        await BestEffort.TryAsync(() => AnnounceAsync(operation.Changes, cancellationToken)).ConfigureAwait(false);
    }

    // MARK: Snooze

    /// <summary>Takes the threads out of the Inbox now (an undoable archive) and brings them back at <paramref name="until"/>. Local, as on the Mac.</summary>
    public async Task<MailOperation?> SnoozeAsync(IReadOnlyList<string> threads, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            throw SyncException.Invalid("no threads to snooze");
        }

        if (until <= Clock.Now())
        {
            throw SyncException.Invalid("the snooze time has passed");
        }

        var operation = await PerformAsync(OperationKind.Snooze, threads, remove: [SystemLabel.Inbox], cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var thread in threads)
        {
            await Store.SaveSnoozeAsync(
                new Snooze(AccountId, thread, until, Clock.Now(), [SystemLabel.Inbox, SystemLabel.Unread], operation?.Id),
                cancellationToken).ConfigureAwait(false);
        }

        Wake();
        return operation;
    }

    /// <summary>Cancels the snooze and puts the threads back in the Inbox (not marked unread).</summary>
    public async Task UnsnoozeAsync(IReadOnlyList<string> threads, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(threads);
        var woken = new List<string>();
        foreach (var thread in threads)
        {
            if (await Store.GetSnoozeAsync(AccountId, thread, cancellationToken).ConfigureAwait(false) is null)
            {
                continue;
            }

            await Store.RemoveSnoozeAsync(AccountId, thread, cancellationToken).ConfigureAwait(false);
            woken.Add(thread);
        }

        await PerformAsync(OperationKind.Move, woken, add: [SystemLabel.Inbox], cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Brings back the snoozes whose time has come, as unread Inbox threads.</summary>
    internal async Task WakeDueSnoozesAsync(CancellationToken cancellationToken)
    {
        if (await BestEffort.TryAsync(() => Store.GetDueSnoozesAsync(Clock.Now(), cancellationToken)).ConfigureAwait(false) is not { } all)
        {
            return;
        }

        var due = all.Where(snooze => snooze.AccountId == AccountId).ToList();
        var woken = new List<string>();
        foreach (var snooze in due)
        {
            var done = await BestEffort.TryAsync(async () =>
            {
                await Store.RemoveSnoozeAsync(AccountId, snooze.ThreadId, cancellationToken).ConfigureAwait(false);
                await PerformAsync(OperationKind.Move, [snooze.ThreadId], add: snooze.RestoreLabelIds, cancellationToken: cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (done)
            {
                woken.Add(snooze.ThreadId);
            }
        }

        if (woken.Count > 0)
        {
            Emit(new SyncEventKind.SnoozeWoke(woken.ToValueList()));
        }
    }

    /// <summary>A new message that lands in the Inbox of a snoozed thread wakes it before its time.</summary>
    internal async Task WakeSnoozesForNewMailAsync(IReadOnlyCollection<string> messageIds, CancellationToken cancellationToken)
    {
        var woken = new List<string>();
        foreach (var id in messageIds)
        {
            if (await Store.GetMessageAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is not { } message
                || !message.LabelIds.Contains(SystemLabel.Inbox)
                || await Store.GetSnoozeAsync(AccountId, message.ThreadId, cancellationToken).ConfigureAwait(false) is null)
            {
                continue;
            }

            await Store.RemoveSnoozeAsync(AccountId, message.ThreadId, cancellationToken).ConfigureAwait(false);
            woken.Add(message.ThreadId);
        }

        if (woken.Count > 0)
        {
            Emit(new SyncEventKind.SnoozeWoke(woken.ToValueList()));
        }
    }
}
