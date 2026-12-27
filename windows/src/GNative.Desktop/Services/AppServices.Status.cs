using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Sync;
using GNative.Desktop.Mail;

namespace GNative.Desktop.Services;

public sealed partial class AppServices
{
    /// <summary>
    /// The account shows it is working. If it then shows nothing for the stale limit, the footer is told to look again (and ignores it).
    /// </summary>
    private void NoteSyncActivity(AccountId account)
    {
        var stale = _configuration.SyncStaleAfter;
        var source = new CancellationTokenSource();
        lock (_gate)
        {
            _syncActivity[account] = _time.GetUtcNow();
            if (_watchdogs.Remove(account, out var previous))
            {
                previous.Cancel();
                previous.Dispose();
            }

            _watchdogs[account] = source;
        }

        _ = WatchAsync(account, stale + TimeSpan.FromMilliseconds(50), source.Token);
    }

    private async Task WatchAsync(AccountId account, TimeSpan after, CancellationToken token)
    {
        try
        {
            await Task.Delay(after, _time, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        DateTimeOffset? last;
        lock (_gate)
        {
            last = _syncActivity.TryGetValue(account, out var value) ? value : null;
        }

        if (last is { } seen && _time.GetUtcNow() - seen >= _configuration.SyncStaleAfter)
        {
            Hub.Publish([account]);
        }
    }

    internal AccountConnection ConnectionOf(AccountId id)
    {
        lock (_gate)
        {
            if (_needsLogin.Contains(id))
            {
                return AccountConnection.SignInExpired;
            }

            var status = _statuses.GetValueOrDefault(id);
            return status switch
            {
                AccountSyncStatus.LoginExpired => AccountConnection.SignInExpired,
                AccountSyncStatus.Offline => AccountConnection.Offline,
                AccountSyncStatus.Syncing when !_lastSync.ContainsKey(id) => AccountConnection.Syncing,
                _ => !_lastSync.ContainsKey(id) && status is null && _coordinator.SyncFor(id) is not null ? AccountConnection.Syncing : AccountConnection.Normal,
            };
        }
    }

    /// <summary>Unread Inbox threads, in total and per account (the badge, the tray).</summary>
    public async Task<UnreadSummary> UnreadSummaryAsync()
    {
        var perAccount = new Dictionary<AccountId, int>();
        foreach (var account in OrderedAccounts())
        {
            perAccount[account.Id] = await InboxUnreadAsync(account.Id).ConfigureAwait(false);
        }

        return new UnreadSummary(perAccount);
    }

    /// <summary>
    /// Unread Inbox messages: the server's exact number (IMAP STATUS, adjusted by local edits) once it has answered, and until then the
    /// unread threads downloaded so far.
    /// </summary>
    internal async Task<int> InboxUnreadAsync(AccountId account)
    {
        var stored = await BestEffort(() => _store.GetMailboxCountsAsync(account)).ConfigureAwait(false);
        if (stored is not null && stored.TryGetValue(SystemLabel.Inbox, out var known))
        {
            return known.Unread;
        }

        var counts = await BestEffort(() => _store.GetUnreadCountsAsync(account)).ConfigureAwait(false);
        return counts is not null && counts.TryGetValue(SystemLabel.Inbox, out var inbox) ? inbox : 0;
    }

    internal async Task RefreshBadgeAsync() => await _configuration.Badge.UpdateAsync(await UnreadSummaryAsync().ConfigureAwait(false)).ConfigureAwait(false);

    /// <summary>The accounts of the rail, with their unread counts and connection.</summary>
    public async Task<IReadOnlyList<RailAccount>> RailAccountsAsync()
    {
        var summary = await UnreadSummaryAsync().ConfigureAwait(false);
        return
        [
            .. OrderedAccounts().Select(account =>
                new RailAccount(account.Id, account.Name, account.Email, summary.PerAccount.GetValueOrDefault(account.Id), ConnectionOf(account.Id))),
        ];
    }

    /// <summary>The sidebar footer: syncing progress, offline, a failure, or the time of the last sync.</summary>
    public SyncStatus AggregateStatus(DateTimeOffset? now = null)
    {
        var at = now ?? _time.GetUtcNow();
        lock (_gate)
        {
            // A page load (LoadMore) reports progress without a cycle, so an account with a count in flight is working too.
            var working = _accounts.Where(account =>
                (_statuses.GetValueOrDefault(account.Id) is AccountSyncStatus.Syncing || _progress.ContainsKey(account.Id))
                && at - _syncActivity.GetValueOrDefault(account.Id, DateTimeOffset.MinValue) < _configuration.SyncStaleAfter).ToList();
            if (working.Count > 0)
            {
                var done = working.Sum(account => _progress.TryGetValue(account.Id, out var count) ? count.Done : 0);
                var total = working.Sum(account => _progress.TryGetValue(account.Id, out var count) ? count.Total : 0);
                return SyncStatus.Syncing(done, total);
            }

            DateTimeOffset? lastSynced = _lastSync.Count == 0 ? null : _lastSync.Values.Max();
            if (_accounts.Count > 0 && _accounts.All(account => _statuses.GetValueOrDefault(account.Id) is AccountSyncStatus.Offline))
            {
                return SyncStatus.Offline(lastSynced);
            }

            foreach (var account in _accounts)
            {
                if (_statuses.GetValueOrDefault(account.Id) is AccountSyncStatus.Failed failed)
                {
                    return SyncStatus.Failed(failed.Message);
                }
            }

            return SyncStatus.Synced(lastSynced ?? at);
        }
    }

    /// <summary>The user scrolled or paged a list: every account's background prefetch stays quiet for a few seconds.</summary>
    public void NoteUserActivity()
    {
        foreach (var id in _coordinator.AccountIds)
        {
            _coordinator.SyncFor(id)?.NoteUserActivity();
        }
    }
}
