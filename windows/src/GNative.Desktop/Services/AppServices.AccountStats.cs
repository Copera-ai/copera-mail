using System.Runtime.CompilerServices;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Services;

/// <summary>What an account's Settings page reads: the stored server counts, the download in flight and the last sync (AppServices+AccountStats.swift).</summary>
public sealed partial class AppServices
{
    /// <summary>
    /// The account's mailbox numbers. <paramref name="includeStorage"/> also measures the cached bodies and attachments (a scan of the blobs:
    /// ask once, not on every update). Null for an account that is not here.
    /// </summary>
    public async Task<AccountMailboxSummary?> MailboxSummaryAsync(AccountId account, bool includeStorage)
    {
        if (Account(account) is null)
        {
            return null;
        }

        var counts = await BestEffort(() => _store.GetMailboxCountsAsync(account)).ConfigureAwait(false);
        MailboxCount? inbox = counts is not null && counts.TryGetValue(SystemLabel.Inbox, out var inboxCount) ? inboxCount : null;
        MailboxCount? all = counts is not null && counts.TryGetValue(MailStore.AllMailCountKey, out var allCount) ? allCount : null;
        long? storage = null;
        if (includeStorage && await BestEffort(() => _store.GetCacheUsageAsync(account)).ConfigureAwait(false) is { } usage)
        {
            storage = usage.BlobBytes;
        }

        var downloaded = await BestEffort(() => _store.GetMessageCountAsync(account)).ConfigureAwait(false);
        MailboxDownload? download = null;
        DateTimeOffset? last = null;
        lock (_gate)
        {
            if (_progress.TryGetValue(account, out var progress))
            {
                download = new MailboxDownload(progress.Done, progress.Total);
            }

            if (_lastSync.TryGetValue(account, out var seen))
            {
                last = seen;
            }
        }

        return new AccountMailboxSummary
        {
            AllMailMessages = all?.Messages,
            InboxMessages = inbox?.Messages,
            InboxUnread = inbox?.Unread,
            DownloadedMessages = downloaded,
            Download = download,
            LastSync = last,
            StorageBytes = storage,
        };
    }

    /// <summary>The updates of one account (the hub's stream keeps the changes of the others out).</summary>
    public async IAsyncEnumerable<AccountId> MailboxUpdatesAsync(AccountId account, [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        await foreach (var update in Hub.StreamAsync(cancellation).ConfigureAwait(false))
        {
            if (update.ChangedAccounts.Contains(account))
            {
                yield return account;
            }
        }
    }
}
