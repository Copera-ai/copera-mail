using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Search;
using GNative.Core.Store;
using GNative.Desktop.Mail;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Services;

public sealed partial class LiveMailSource
{
    private IReadOnlyList<AccountId> ScopeAccounts(AccountScope scope, IReadOnlyList<AccountId> all)
    {
        if (scope.IsAll)
        {
            return all;
        }

        if (scope.Account is { } single)
        {
            return all.Contains(single) ? [single] : [];
        }

        // The members that still exist, in rail order. An unknown view is an empty list.
        var members = _services.Preferences.Views.Views.FirstOrDefault(view => view.Id == scope.View)?.AccountIds.ToHashSet() ?? [];
        return [.. all.Where(members.Contains)];
    }

    private async Task<IReadOnlyList<ThreadRow>> BuildRowsAsync(ThreadQuery query, IReadOnlyList<AccountId> all, CancellationToken cancellationToken)
    {
        var accounts = ScopeAccounts(query.Scope, all);
        var pins = await PinnedKeysAsync(accounts).ConfigureAwait(false);
        var snoozes = await SnoozeDatesAsync(accounts).ConfigureAwait(false);
        List<MailThread> found;
        var chips = false;
        if (query.IsSearch)
        {
            found = await SearchAsync(query, accounts, cancellationToken).ConfigureAwait(false);
            chips = true;
        }
        else
        {
            found = await MailboxThreadsAsync(query, accounts, snoozes).ConfigureAwait(false);
        }

        var shown = found.Where(thread => Passes(thread, query.Filter)).ToList();
        var ends = await ThreadEndsAsync(shown).ConfigureAwait(false);
        var rows = shown.Select(thread => ToRow(thread, ends.GetValueOrDefault(new ThreadKey(thread.AccountId, thread.Id)), query, pins, snoozes, chips)).ToList();
        var oldestFirst = query.Sort == ListSort.Oldest;
        rows.Sort((left, right) => ThreadRow.ListOrder(left, right, oldestFirst));
        return rows;
    }

    internal static bool Passes(MailThread thread, ListFilter filter) => filter switch
    {
        ListFilter.Unread => thread.IsUnread,
        ListFilter.Starred => thread.LabelIds.Contains(SystemLabel.Starred),
        ListFilter.HasFiles => thread.HasAttachments,
        _ => true,
    };

    private async Task<List<MailThread>> MailboxThreadsAsync(ThreadQuery query, IReadOnlyList<AccountId> accounts, Dictionary<ThreadKey, DateTimeOffset> snoozes)
    {
        var limit = LimitOf(query);
        if (accounts.Count == 0)
        {
            return [];
        }

        switch (query.Mailbox)
        {
            case MailboxSelection.LabelBox label:
                return accounts.Contains(label.Account)
                    ? [.. (await _store.GetThreadsAsync(StoreMailbox.ForLabel(label.Account, label.LabelId), limit).ConfigureAwait(false)).Threads]
                    : [];
            case MailboxSelection.SystemBox { Mailbox: SystemMailbox.Snoozed }:
                var found = new List<MailThread>();
                foreach (var key in snoozes.Keys)
                {
                    if (await _store.GetThreadAsync(key.Account, key.ThreadId).ConfigureAwait(false) is { } thread)
                    {
                        found.Add(thread);
                    }
                }

                return found;
            case MailboxSelection.SystemBox system when MailboxLabels.LabelId(system.Mailbox) is { } labelId:
                // One query over every account in scope: the unified mailbox receives all of them.
                var target = accounts.Count == 1 ? StoreMailbox.ForLabel(accounts[0], labelId) : StoreMailbox.Unified(accounts, labelId);
                return [.. (await _store.GetThreadsAsync(target, limit).ConfigureAwait(false)).Threads];
            default:
                var merged = new List<MailThread>();
                foreach (var account in accounts)
                {
                    merged.AddRange((await _store.GetThreadsAsync(StoreMailbox.AllMail(account), limit).ConfigureAwait(false)).Threads);
                }

                return merged;
        }
    }

    private async Task<List<MailThread>> SearchAsync(ThreadQuery query, IReadOnlyList<AccountId> accounts, CancellationToken cancellationToken)
    {
        var selection = query.Scope.Account is { } single ? AccountSelection.ForAccount(single)
            : query.Scope.IsView ? AccountSelection.Subset(accounts)
            : AccountSelection.All;
        var outcome = await _services.CreateSearchService()
            .SearchAsync(query.Search, new SearchScope(query.SearchIn, selection), cancellationToken: cancellationToken).ConfigureAwait(false);
        return [.. outcome.Results.Select(result => result.Thread).Where(thread => accounts.Contains(thread.AccountId))];
    }

    private async Task<HashSet<ThreadKey>> PinnedKeysAsync(IReadOnlyList<AccountId> accounts)
    {
        var keys = new HashSet<ThreadKey>();
        foreach (var account in accounts)
        {
            foreach (var pin in await _store.GetPinsAsync(account).ConfigureAwait(false))
            {
                _ = keys.Add(new ThreadKey(account, pin.ThreadId));
            }
        }

        return keys;
    }

    private async Task<Dictionary<ThreadKey, DateTimeOffset>> SnoozeDatesAsync(IReadOnlyList<AccountId> accounts)
    {
        var dates = new Dictionary<ThreadKey, DateTimeOffset>();
        foreach (var account in accounts)
        {
            foreach (var snooze in await _store.GetSnoozesAsync(account).ConfigureAwait(false))
            {
                dates[new ThreadKey(account, snooze.ThreadId)] = snooze.Until;
            }
        }

        return dates;
    }

    /// <summary>The newest message's sender and recipient of each thread, one query per account.</summary>
    private async Task<Dictionary<ThreadKey, ThreadEnds>> ThreadEndsAsync(IReadOnlyList<MailThread> threads)
    {
        var result = new Dictionary<ThreadKey, ThreadEnds>();
        foreach (var group in threads.GroupBy(thread => thread.AccountId))
        {
            var ends = await _store.GetThreadEndsAsync(group.Key, [.. group.Select(thread => thread.Id)]).ConfigureAwait(false);
            foreach (var (id, value) in ends)
            {
                result[new ThreadKey(group.Key, id)] = value;
            }
        }

        return result;
    }

    private static ThreadRow ToRow(
        MailThread thread,
        ThreadEnds? ends,
        ThreadQuery query,
        HashSet<ThreadKey> pins,
        Dictionary<ThreadKey, DateTimeOffset> snoozes,
        bool searchChip)
    {
        var key = new ThreadKey(thread.AccountId, thread.Id);
        var isDraft = thread.LabelIds.Contains(SystemLabel.Draft);
        var showsRecipient = isDraft || LabelIdOf(query.Mailbox) == SystemLabel.Sent;
        var person = showsRecipient ? ends?.FirstRecipient : ends?.From ?? (thread.Participants.Count > 0 ? thread.Participants[0] : null);
        return new ThreadRow(
            key,
            person is null ? string.Empty : person.Name ?? person.Email,
            thread.Subject,
            HtmlText.DecodeSnippet(thread.Snippet),
            thread.LastDate)
        {
            MessageCount = thread.MessageCount,
            HasAttachment = thread.HasAttachments,
            IsUnread = thread.IsUnread,
            IsStarred = thread.LabelIds.Contains(SystemLabel.Starred),
            IsPinned = pins.Contains(key),
            SnoozedUntil = snoozes.TryGetValue(key, out var until) ? until : null,
            IsDraft = isDraft,
            MailboxChip = searchChip ? Chip(thread) : null,
        };
    }

    private static string Chip(MailThread thread)
    {
        (string Label, string Name)[] order =
        [
            (SystemLabel.Inbox, "Inbox"), (SystemLabel.Sent, "Sent"), (SystemLabel.Draft, "Drafts"), (SystemLabel.Trash, "Trash"), (SystemLabel.Spam, "Spam"),
        ];
        return order.FirstOrDefault(pair => thread.LabelIds.Contains(pair.Label)).Name ?? "All Mail";
    }

    // Paging

    private static string LimitKey(ThreadQuery query) => query.Scope.Account?.Value + "|" + query.Scope.View + "|" + query.Mailbox;

    private int LimitOf(ThreadQuery query)
    {
        lock (_gate)
        {
            return _limits.GetValueOrDefault(LimitKey(query), PageSize);
        }
    }

    /// <summary>The key a mailbox is paged under: its Gmail label, or the synthetic key of All Mail. Snoozed is local and has none.</summary>
    internal static string? LabelIdOf(MailboxSelection mailbox) => mailbox switch
    {
        MailboxSelection.SystemBox { Mailbox: SystemMailbox.AllMail } => Core.Sync.SyntheticMailbox.AllMail,
        MailboxSelection.SystemBox system => MailboxLabels.LabelId(system.Mailbox),
        MailboxSelection.LabelBox label => label.LabelId,
        _ => null,
    };
}
