using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Desktop.Mail;

namespace GNative.Desktop.Services;

/// <summary>The actions of the live source: each runs through the account's journal, so the list changes at once and Gmail follows (LiveMainWindowDataSource+Actions.swift).</summary>
public sealed partial class LiveMailSource
{
    private static IEnumerable<IGrouping<AccountId, ThreadKey>> ByAccount(IReadOnlyList<ThreadKey> keys) => keys.GroupBy(key => key.Account);

    /// <inheritdoc/>
    public async Task<UndoToken?> PerformAsync(ThreadAction action, IReadOnlyList<ThreadKey> keys)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return null;
        }

        var operations = new Dictionary<AccountId, IReadOnlyList<long>>();
        var pinned = new List<ThreadKey>();
        var unpinned = new List<ThreadKey>();
        foreach (var group in ByAccount(keys))
        {
            var ids = group.Select(key => key.ThreadId).ToList();
            var touched = await ApplyAsync(action, group.Key, ids).ConfigureAwait(false);
            if (touched is { } operation)
            {
                operations[group.Key] = [operation];
            }

            switch (action.Kind)
            {
                case ThreadActionKind.Pin:
                    pinned.AddRange(group);
                    break;
                case ThreadActionKind.Unpin:
                    unpinned.AddRange(group);
                    break;
                default:
                    break;
            }
        }

        _services.Hub.Publish(operations.Keys.Concat(pinned.Select(key => key.Account)).Concat(unpinned.Select(key => key.Account)).Distinct().ToList());
        if (operations.Count == 0 && pinned.Count == 0 && unpinned.Count == 0)
        {
            return null;
        }

        return new UndoToken(Guid.NewGuid(), operations, pinned, unpinned, Describe(action, keys.Count));
    }

    private async Task<long?> ApplyAsync(ThreadAction action, AccountId account, IReadOnlyList<string> threads)
    {
        switch (action.Kind)
        {
            case ThreadActionKind.Pin:
                foreach (var thread in threads)
                {
                    await _store.PinAsync(account, thread).ConfigureAwait(false);
                }

                return null;
            case ThreadActionKind.Unpin:
                foreach (var thread in threads)
                {
                    await _store.UnpinAsync(account, thread).ConfigureAwait(false);
                }

                return null;
        }

        var sync = _services.Sync(account);
        if (sync is null)
        {
            return null;
        }

        var operation = action.Kind switch
        {
            ThreadActionKind.Archive => await sync.ArchiveAsync(threads).ConfigureAwait(false),
            ThreadActionKind.Trash => await sync.TrashAsync(threads).ConfigureAwait(false),
            ThreadActionKind.ReportSpam => await sync.ReportSpamAsync(threads).ConfigureAwait(false),
            ThreadActionKind.MarkRead => await sync.MarkReadAsync(threads).ConfigureAwait(false),
            ThreadActionKind.MarkUnread => await sync.MarkUnreadAsync(threads).ConfigureAwait(false),
            ThreadActionKind.Star => await sync.StarAsync(threads).ConfigureAwait(false),
            ThreadActionKind.Unstar => await sync.UnstarAsync(threads).ConfigureAwait(false),
            ThreadActionKind.RestoreToInbox => await sync.PerformAsync(OperationKind.Move, threads, add: [SystemLabel.Inbox], remove: [SystemLabel.Trash, SystemLabel.Spam]).ConfigureAwait(false),
            ThreadActionKind.Snooze => await sync.SnoozeAsync(threads, action.Until ?? _time.GetUtcNow().AddHours(1)).ConfigureAwait(false),
            ThreadActionKind.Unsnooze => await UnsnoozeAsync(sync, threads).ConfigureAwait(false),
            _ => null,
        };
        return operation?.Id;
    }

    private static async Task<MailOperation?> UnsnoozeAsync(Core.Sync.AccountSync sync, IReadOnlyList<string> threads)
    {
        await sync.UnsnoozeAsync(threads).ConfigureAwait(false);
        return null;
    }

    /// <inheritdoc/>
    public async Task<UndoToken?> SetLabelAsync(string labelId, bool applied, IReadOnlyList<ThreadKey> keys)
    {
        ArgumentNullException.ThrowIfNull(labelId);
        ArgumentNullException.ThrowIfNull(keys);
        var operations = new Dictionary<AccountId, IReadOnlyList<long>>();
        foreach (var group in ByAccount(keys))
        {
            if (_services.Sync(group.Key) is not { } sync)
            {
                continue;
            }

            var ids = group.Select(key => key.ThreadId).ToList();
            var operation = await sync.PerformAsync(
                OperationKind.Label,
                ids,
                add: applied ? [labelId] : null,
                remove: applied ? null : [labelId]).ConfigureAwait(false);
            if (operation is not null)
            {
                operations[group.Key] = [operation.Id];
            }
        }

        _services.Hub.Publish(operations.Keys.ToList());
        return operations.Count == 0 ? null : new UndoToken(Guid.NewGuid(), operations, [], [], applied ? "Label added" : "Label removed");
    }

    /// <inheritdoc/>
    public async Task<UndoToken?> MoveAsync(IReadOnlyList<ThreadKey> keys, string labelId)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var operations = new Dictionary<AccountId, IReadOnlyList<long>>();
        foreach (var group in ByAccount(keys))
        {
            if (_services.Sync(group.Key) is not { } sync)
            {
                continue;
            }

            var operation = await sync.MoveAsync([.. group.Select(key => key.ThreadId)], labelId).ConfigureAwait(false);
            if (operation is not null)
            {
                operations[group.Key] = [operation.Id];
            }
        }

        _services.Hub.Publish(operations.Keys.ToList());
        return operations.Count == 0 ? null : new UndoToken(Guid.NewGuid(), operations, [], [], "Moved");
    }

    /// <inheritdoc/>
    public async Task UndoAsync(UndoToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var touched = new HashSet<AccountId>();
        foreach (var (account, ids) in token.Operations)
        {
            if (_services.Sync(account) is not { } sync)
            {
                continue;
            }

            foreach (var id in ids)
            {
                _ = await sync.UndoAsync(id).ConfigureAwait(false);
            }

            _ = touched.Add(account);
        }

        foreach (var key in token.Pinned)
        {
            await _store.UnpinAsync(key.Account, key.ThreadId).ConfigureAwait(false);
            _ = touched.Add(key.Account);
        }

        foreach (var key in token.Unpinned)
        {
            await _store.PinAsync(key.Account, key.ThreadId).ConfigureAwait(false);
            _ = touched.Add(key.Account);
        }

        _services.Hub.Publish(touched.ToList());
    }

    private static string Describe(ThreadAction action, int count)
    {
        var noun = count == 1 ? "Conversation" : $"{count} conversations";
        return action.Kind switch
        {
            ThreadActionKind.Archive => $"{noun} archived",
            ThreadActionKind.Trash => $"{noun} moved to Trash",
            ThreadActionKind.ReportSpam => $"{noun} reported as spam",
            ThreadActionKind.MarkRead => $"{noun} marked as read",
            ThreadActionKind.MarkUnread => $"{noun} marked as unread",
            ThreadActionKind.Star => $"{noun} starred",
            ThreadActionKind.Unstar => $"{noun} unstarred",
            ThreadActionKind.Pin => $"{noun} pinned",
            ThreadActionKind.Unpin => $"{noun} unpinned",
            ThreadActionKind.Snooze => $"{noun} snoozed",
            ThreadActionKind.Unsnooze => $"{noun} unsnoozed",
            _ => string.Empty,
        };
    }
}
