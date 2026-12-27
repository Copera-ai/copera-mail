using GNative.Core.Imap;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

/// <summary>The exact numbers of the sidebar: IMAP STATUS (MESSAGES, UNSEEN) of every system mailbox and, less often, of every user label.</summary>
public sealed partial class AccountSync
{
    /// <summary>
    /// Asks the server for the counts and stores them. Runs after each cycle that did something, and otherwise at most every
    /// <see cref="SyncConfig.CountsInterval"/>. While local actions are waiting to be uploaded the answers are not applied: the server has not
    /// seen them yet, so the optimistic numbers stay until the queue is empty. A failing STATUS never fails the cycle.
    /// </summary>
    internal async Task RefreshCountsAsync(bool force, CancellationToken cancellationToken)
    {
        var now = Clock.Now();
        var names = Names;
        bool labelsDue;
        lock (_gate)
        {
            if (!force && _lastCountsRefresh is { } last && now - last < Config.CountsInterval)
            {
                return;
            }

            labelsDue = _lastLabelCountsRefresh is not { } labelsLast || now - labelsLast >= Config.LabelCountsInterval;
            if (labelsDue)
            {
                _lastLabelCountsRefresh = now;
            }
        }

        List<(string Key, string Mailbox)> targets =
        [
            (SystemLabel.Inbox, names.Inbox),
            (SystemLabel.Draft, names.Drafts),
            (SystemLabel.Spam, names.Spam),
            (SystemLabel.Trash, names.Trash),
            (SystemLabel.Sent, names.Sent),
            (MailStore.AllMailCountKey, names.AllMail),
        ];
        if (labelsDue)
        {
            var labels = await BestEffort.TryAsync(() => Store.GetLabelsAsync(AccountId, cancellationToken)).ConfigureAwait(false) ?? [];
            targets.AddRange(labels.Where(label => label.Kind == LabelKind.User).Select(label => (label.Id, label.Id)));
        }

        var counts = new Dictionary<string, MailboxCount>(StringComparer.Ordinal);
        var failures = 0;
        foreach (var (key, mailbox) in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (failures >= 3)
            {
                break;
            }

            try
            {
                var answer = await Server.StatusAsync(mailbox, cancellationToken).ConfigureAwait(false);
                if (answer.Messages is { } messages)
                {
                    counts[key] = new MailboxCount(messages, answer.Unseen ?? 0);
                }

                _heartbeat.Beat();
            }
#pragma warning disable CA1031 // The numbers are an extra: a refused or failed STATUS is skipped (three in a row end the round) and never fails the cycle.
            catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
            {
                failures++;
            }
        }

        lock (_gate)
        {
            _lastCountsRefresh = now;
        }

        if (counts.Count == 0)
        {
            return;
        }

        var waiting = await BestEffort.TryAsync(() => Store.GetPendingOperationsAsync(AccountId, cancellationToken)).ConfigureAwait(false);
        if (waiting is null || waiting.Count > 0)
        {
            return;
        }

        if (await BestEffort.TryAsync(() => Store.SetMailboxCountsAsync(AccountId, counts, now, cancellationToken)).ConfigureAwait(false) == true)
        {
            Emit(new SyncEventKind.CountsChanged());
        }
    }

    /// <summary>
    /// The signed change an action makes to the counts of each label, from the messages' labels before it. Every label of the messages is
    /// returned: the store ignores those it has no count for.
    /// </summary>
    internal async Task<Dictionary<string, MailboxCount>> CountDeltasAsync(
        IEnumerable<string> messageIds,
        IReadOnlyCollection<string> add,
        IReadOnlyCollection<string> remove,
        CancellationToken cancellationToken)
    {
        var deltas = new Dictionary<string, MailboxCount>(StringComparer.Ordinal);
        foreach (var id in messageIds)
        {
            if (await BestEffort.TryAsync(() => Store.GetMessageAsync(AccountId, id, cancellationToken)).ConfigureAwait(false) is not { } message)
            {
                continue;
            }

            var before = message.LabelIds.ToHashSet(StringComparer.Ordinal);
            var after = new HashSet<string>(before, StringComparer.Ordinal);
            after.UnionWith(add);
            after.ExceptWith(remove);
            var wasUnread = before.Contains(SystemLabel.Unread);
            var isUnread = after.Contains(SystemLabel.Unread);
            foreach (var label in before.Union(after).Where(label => label != SystemLabel.Unread))
            {
                var inBefore = before.Contains(label);
                var inAfter = after.Contains(label);
                var delta = deltas.GetValueOrDefault(label);
                deltas[label] = new MailboxCount(
                    delta.Messages + (inAfter ? 1 : 0) - (inBefore ? 1 : 0),
                    delta.Unread + (inAfter && isUnread ? 1 : 0) - (inBefore && wasUnread ? 1 : 0));
            }
        }

        return deltas;
    }
}
