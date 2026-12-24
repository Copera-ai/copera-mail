using GNative.Core.Gmail;
using GNative.Core.Gmail.Mapping;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

/// <summary>What <c>history.list</c> said since the stored id.</summary>
internal sealed class HistoryDigest
{
    public HistoryDigest(ulong startHistoryId)
    {
        StartHistoryId = startHistoryId;
        LastHistoryId = startHistoryId;
    }

    public ulong LastHistoryId { get; private set; }

    /// <summary>The id the pass started from.</summary>
    public ulong StartHistoryId { get; }

    /// <summary>Message id to thread id, for messages added.</summary>
    public Dictionary<string, string> Added { get; } = [];

    public HashSet<string> Deleted { get; } = [];

    public Dictionary<string, LabelChange> LabelChanges { get; } = [];

    /// <summary>Nothing changed in the mailbox since the last pass.</summary>
    public bool IsEmpty => Added.Count == 0 && Deleted.Count == 0 && LabelChanges.Count == 0;

    public void Absorb(HistoryPage page)
    {
        foreach (var record in page.History)
        {
            foreach (var item in record.MessagesAdded ?? [])
            {
                Added[item.Message.Id] = item.Message.ThreadId ?? item.Message.Id;
            }

            foreach (var item in record.MessagesDeleted ?? [])
            {
                Deleted.Add(item.Message.Id);
            }

            foreach (var item in record.LabelsAdded ?? [])
            {
                Merge(item.Message.Id, item.LabelIds ?? [], []);
            }

            foreach (var item in record.LabelsRemoved ?? [])
            {
                Merge(item.Message.Id, [], item.LabelIds ?? []);
            }
        }

        if (GmailThreadMapper.ParseId(page.HistoryId) is { } id)
        {
            LastHistoryId = Math.Max(LastHistoryId, id);
        }
    }

    private void Merge(string id, IReadOnlyList<string> add, IReadOnlyList<string> remove)
    {
        if (!LabelChanges.TryGetValue(id, out var entry))
        {
            entry = new LabelChange();
            LabelChanges[id] = entry;
        }

        entry.Add.UnionWith(add);
        entry.Add.ExceptWith(remove);
        entry.Remove.UnionWith(remove);
        entry.Remove.ExceptWith(add);
    }

    internal sealed class LabelChange
    {
        public HashSet<string> Add { get; } = [];

        public HashSet<string> Remove { get; } = [];
    }
}

public sealed partial class AccountSync
{
    /// <summary>
    /// Applies <c>history.list</c> from <paramref name="startId"/> and stores the new id together with the data. A 404 means the id is
    /// too old: the visible mailboxes are resynced instead.
    /// </summary>
    internal async Task IncrementalSyncAsync(ulong startId, bool announce, CancellationToken cancellationToken)
    {
        await SyncLabelsAsync(cancellationToken).ConfigureAwait(false);
        var digest = new HistoryDigest(startId);
        string? token = null;
        try
        {
            do
            {
                var parameters = HistoryParams.ForSync with { PageToken = token };
                var page = await Client.ListHistoryAsync(startId.ToString(System.Globalization.CultureInfo.InvariantCulture), parameters, cancellationToken).ConfigureAwait(false);
                digest.Absorb(page);
                token = page.NextPageToken;
            }
            while (token is not null);
        }
        catch (GmailException error) when (error.Kind == GmailErrorKind.HistoryExpired)
        {
            RevealCycle();
            await ReconcileAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        await ApplyAsync(digest, announce, cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyAsync(HistoryDigest digest, bool announce, CancellationToken cancellationToken)
    {
        // An idle poll: nothing to store, announce or publish.
        if (digest.IsEmpty)
        {
            if (digest.LastHistoryId != digest.StartHistoryId)
            {
                await Store.SetSyncStateAsync(new SyncState(AccountId, digest.LastHistoryId, Clock.Now()), cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        RevealCycle();
        var affected = new HashSet<string>();
        var newlyKnown = new HashSet<string>();
        foreach (var id in digest.Added.Keys.Where(key => !digest.Deleted.Contains(key)))
        {
            if (await Store.GetMessageAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is null)
            {
                newlyKnown.Add(id);
            }
        }

        affected.UnionWith(await RemoveDeletedAsync(digest.Deleted, cancellationToken).ConfigureAwait(false));
        var skipped = await PendingMessageIdsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (id, change) in digest.LabelChanges)
        {
            if (digest.Added.ContainsKey(id) || digest.Deleted.Contains(id) || skipped.Contains(id))
            {
                continue;
            }

            if (await Store.GetMessageAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is not { } message)
            {
                continue;
            }

            await Store.ModifyLabelsAsync(AccountId, [id], [.. change.Add], [.. change.Remove], cancellationToken).ConfigureAwait(false);
            affected.Add(message.ThreadId);
        }

        var threadIds = digest.Added.Where(pair => !digest.Deleted.Contains(pair.Key)).Select(pair => pair.Value).ToHashSet();

        // Mail that just arrived is read in full right away (interactive lane), so opening it, or its notification, never waits and it is
        // searchable at once. A big catch-up (a long time offline) is left to the metadata pass and the background prefetch.
        var arrived = newlyKnown.Select(id => digest.Added[id]).ToHashSet();
        var urgent = arrived.Count <= Config.Prefetch.NewMailFullLimit ? arrived : [];
        affected.UnionWith(await DownloadAsync([.. urgent.Order(StringComparer.Ordinal)], forceFull: true, cancellationToken).ConfigureAwait(false));
        affected.UnionWith(await DownloadAsync([.. threadIds.Except(urgent).Order(StringComparer.Ordinal)], forceFull: false, cancellationToken).ConfigureAwait(false));
        await Store.SetSyncStateAsync(new SyncState(AccountId, digest.LastHistoryId, Clock.Now()), cancellationToken).ConfigureAwait(false);
        await WakeSnoozesForNewMailAsync(newlyKnown, cancellationToken).ConfigureAwait(false);
        if (affected.Count > 0)
        {
            Emit(new SyncEventKind.ThreadsChanged([.. affected.Order(StringComparer.Ordinal)]));
        }

        if (announce)
        {
            await AnnounceNewMessagesAsync(newlyKnown, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes messages Gmail deleted; returns the threads they were in. A thread left empty loses its snooze.</summary>
    private async Task<HashSet<string>> RemoveDeletedAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        var threads = new HashSet<string>();
        var known = new List<string>();
        foreach (var id in ids)
        {
            if (await Store.GetMessageAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is not { } message)
            {
                continue;
            }

            threads.Add(message.ThreadId);
            known.Add(id);
        }

        if (known.Count == 0)
        {
            return threads;
        }

        await Store.DeleteMessagesAsync(AccountId, known, cancellationToken).ConfigureAwait(false);
        foreach (var thread in threads)
        {
            if (await Store.GetThreadAsync(AccountId, thread, cancellationToken).ConfigureAwait(false) is null)
            {
                await Store.RemoveSnoozeAsync(AccountId, thread, cancellationToken).ConfigureAwait(false);
            }
        }

        return threads;
    }

    internal async Task<HashSet<string>> PendingMessageIdsAsync(CancellationToken cancellationToken) =>
        (await Store.GetPendingOperationsAsync(AccountId, cancellationToken).ConfigureAwait(false))
        .SelectMany(operation => operation.Changes.Select(change => change.MessageId))
        .ToHashSet();

    /// <summary>The unread Inbox messages that just arrived (notifications read this).</summary>
    private async Task AnnounceNewMessagesAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        var found = new List<NewMessage>();
        foreach (var id in ids)
        {
            if (await Store.GetMessageAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is not { } message)
            {
                continue;
            }

            if (!message.LabelIds.Contains(SystemLabel.Inbox) || !message.IsUnread)
            {
                continue;
            }

            found.Add(new NewMessage(id, message.ThreadId, message.From?.Name, message.From?.Email, message.Subject, message.Snippet, message.InternalDate));
        }

        if (found.Count > 0)
        {
            Emit(new SyncEventKind.NewMessages(found.OrderBy(message => message.ReceivedAt).ToValueList()));
        }
    }

    // MARK: Expired history

    /// <summary>
    /// History expired: reread the first page of every opened mailbox (and the Inbox), refetch those threads and take the label off
    /// local messages Gmail no longer lists in that stretch. Each mailbox's page token goes back to the first page's.
    /// </summary>
    internal async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var profile = await Client.GetProfileAsync(cancellationToken).ConfigureAwait(false);
        var newId = GmailThreadMapper.ParseId(profile.HistoryId) ?? throw SyncException.MissingHistoryId();
        await SyncLabelsAsync(cancellationToken).ConfigureAwait(false);
        var mailboxes = (await Store.GetMailboxPagesAsync(AccountId, cancellationToken).ConfigureAwait(false)).Select(page => page.LabelId).ToHashSet();
        mailboxes.Add(SystemLabel.Inbox);
        var affected = new HashSet<string>();
        foreach (var labelId in mailboxes.Order(StringComparer.Ordinal))
        {
            var page = await LoadPageAsync(labelId, restart: true, force: true, cancellationToken).ConfigureAwait(false);
            affected.UnionWith(page.ThreadIds);

            // All Mail is no label: there is nothing to take off.
            if (labelId != SyntheticMailbox.AllMail)
            {
                affected.UnionWith(await PruneAsync(labelId, page, cancellationToken).ConfigureAwait(false));
            }
        }

        await Store.SetSyncStateAsync(new SyncState(AccountId, newId, Clock.Now()), cancellationToken).ConfigureAwait(false);
        if (affected.Count > 0)
        {
            Emit(new SyncEventKind.ThreadsChanged([.. affected.Order(StringComparer.Ordinal)]));
        }
    }

    /// <summary>Takes <paramref name="labelId"/> off the local threads that sit inside the window Gmail just listed but are not in it.</summary>
    private async Task<HashSet<string>> PruneAsync(string labelId, MailboxPageResult listed, CancellationToken cancellationToken)
    {
        var local = (await Store.GetThreadsAsync(StoreMailbox.ForLabel(AccountId, labelId), 500, null, cancellationToken).ConfigureAwait(false)).Threads;
        var listedSet = listed.ThreadIds.ToHashSet();
        var boundary = DateTimeOffset.MinValue;
        if (listed.HasMore)
        {
            var inside = local.Where(thread => listedSet.Contains(thread.Id)).Select(thread => thread.LastDate).ToList();
            boundary = inside.Count > 0 ? inside.Min() : DateTimeOffset.MaxValue;
        }

        var skipped = await PendingMessageIdsAsync(cancellationToken).ConfigureAwait(false);
        var affected = new HashSet<string>();
        foreach (var thread in local.Where(thread => !listedSet.Contains(thread.Id) && thread.LastDate >= boundary))
        {
            var ids = (await Store.GetMessageIdsAsync(AccountId, thread.Id, cancellationToken).ConfigureAwait(false)).Where(id => !skipped.Contains(id)).ToList();
            if (ids.Count == 0)
            {
                continue;
            }

            await Store.ModifyLabelsAsync(AccountId, ids, [], [labelId], cancellationToken).ConfigureAwait(false);
            affected.Add(thread.Id);
        }

        return affected;
    }
}
