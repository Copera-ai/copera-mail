using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Search;
using GNative.Core.Store;
using GNative.Desktop.Mail;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Services;

/// <summary>
/// The main window's data, read from the store and written through each account's journal (LiveMainWindowDataSource.swift).
/// Account-scoped on every path: a list of account A only reads A's rows, and an update names the accounts that changed.
/// </summary>
/// <remarks>
/// The window reads it synchronously (<see cref="IMailSource"/>): the answers come from the last snapshot, which a background loop
/// rebuilds from the store each time the services publish an update and hands to the UI context. Asking for a query the snapshot does
/// not hold yet answers an empty list and <see cref="IsLoading"/>; <see cref="Changed"/> follows when the rows are there.
/// </remarks>
public sealed partial class LiveMailSource : ILiveMailSource, IDisposable
{
    /// <summary>Rows asked from the store per page, and added by each "load more".</summary>
    public const int PageSize = 50;

    private sealed record Snapshot(
        IReadOnlyList<RailAccount> Accounts,
        IReadOnlyList<MailboxItem> Mailboxes,
        IReadOnlyDictionary<AccountId, IReadOnlyList<SidebarLabel>> Labels,
        ThreadQuery? Query,
        IReadOnlyList<ThreadRow> Rows,
        SyncStatus Footer,
        DateTimeOffset Now);

    private readonly AppServices _services;
    private readonly MailStore _store;
    private readonly Action<Action> _post;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _limits = [];
    private readonly HashSet<string> _exhausted = [];
    private readonly HashSet<string> _opened = [];
    private readonly HashSet<string> _loadingMore = [];
    private Snapshot _snapshot;
    private ThreadQuery? _wanted;
    private bool _reloading;
    private bool _dirty;
    private bool _disposed;
    private CancellationTokenSource _searchStop = new();

    private LiveMailSource(AppServices services, Action<Action> post, TimeProvider time)
    {
        _services = services;
        _store = services.Store;
        _post = post;
        _time = time;
        _snapshot = new Snapshot([], [], new Dictionary<AccountId, IReadOnlyList<SidebarLabel>>(), null, [], SyncStatus.Synced(time.GetUtcNow()), time.GetUtcNow());
        services.Hub.Delivered += OnUpdate;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    public DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>
    /// Builds the source and waits for its first snapshot, so the window opens on the accounts that exist. <paramref name="post"/> runs an
    /// action on the UI context (null captures the current synchronization context; without one, actions run where they are).
    /// </summary>
    public static async Task<LiveMailSource> CreateAsync(AppServices services, Action<Action>? post = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var context = SynchronizationContext.Current;
        post ??= context is null ? static action => action() : action => context.Post(_ => action(), null);
        var source = new LiveMailSource(services, post, time ?? TimeProvider.System);
        source._snapshot = await source.BuildAsync(null, CancellationToken.None).ConfigureAwait(false);
        return source;
    }

    public void Dispose()
    {
        _disposed = true;
        _services.Hub.Delivered -= OnUpdate;
        _searchStop.Cancel();
        _searchStop.Dispose();
    }

    // IMailSource

    public IReadOnlyList<RailAccount> Accounts() => Volatile.Read(ref _snapshot).Accounts;

    public IReadOnlyList<MailboxItem> Mailboxes() => Volatile.Read(ref _snapshot).Mailboxes;

    public IReadOnlyList<SidebarLabel> Labels(AccountId account) =>
        Volatile.Read(ref _snapshot).Labels.TryGetValue(account, out var labels) ? labels : [];

    public SyncStatus Footer => Volatile.Read(ref _snapshot).Footer;

    public IReadOnlyList<ThreadRow> Threads(ThreadQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var snapshot = Volatile.Read(ref _snapshot);
        bool changed;
        lock (_gate)
        {
            changed = _wanted != query;
            _wanted = query;
        }

        if (changed)
        {
            // A new list: the first page of every mailbox of every account in scope that never read it, and the rows themselves.
            _ = OpenAsync(query);
            RequestReload();
        }

        return snapshot.Query == query ? snapshot.Rows : [];
    }

    public bool IsLoading(ThreadQuery query) => Volatile.Read(ref _snapshot).Query != query;

    public bool HasMore(ThreadQuery query)
    {
        lock (_gate)
        {
            return !query.IsSearch && !_exhausted.Contains(LimitKey(query));
        }
    }

    public void NoteListActivity() => _services.NoteUserActivity();

    public void SyncNow() => _services.SyncAll();

    /// <summary>"Mark all as read" over the inboxes of these accounts.</summary>
    public void MarkInboxRead(IReadOnlyList<AccountId> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        _ = MarkInboxReadAsync(accounts);
    }

    public async Task MarkInboxReadAsync(IReadOnlyList<AccountId> accounts)
    {
        foreach (var account in accounts)
        {
            if (_services.Sync(account) is not { } sync)
            {
                continue;
            }

            var page = await _store.GetThreadsAsync(StoreMailbox.ForLabel(account, SystemLabel.Inbox), 1_000).ConfigureAwait(false);
            var unread = page.Threads.Where(thread => thread.IsUnread).Select(thread => thread.Id).ToList();
            if (unread.Count > 0)
            {
                _ = await sync.MarkReadAsync(unread).ConfigureAwait(false);
            }
        }

        _services.Hub.Publish(accounts);
    }

    // Updates

    private void OnUpdate(DataSourceUpdate update) => RequestReload();

    /// <summary>Rebuilds the snapshot in the background; requests that arrive meanwhile collapse into one more pass.</summary>
    public void RequestReload()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_reloading)
            {
                _dirty = true;
                return;
            }

            _reloading = true;
        }

        _ = Task.Run(ReloadLoopAsync);
    }

    /// <summary>Attempts to read again after a failed snapshot before waiting for the next update.</summary>
    private const int MaxReloadRetries = 5;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>The last snapshot failure (for diagnostics and tests); null when the last one worked.</summary>
    internal Exception? LastReloadError { get; private set; }

    private async Task ReloadLoopAsync()
    {
        var failures = 0;
        while (true)
        {
            ThreadQuery? wanted;
            lock (_gate)
            {
                _dirty = false;
                wanted = _wanted;
            }

            try
            {
                var fresh = await BuildAsync(wanted, _searchStop.Token).ConfigureAwait(false);
                failures = 0;
                LastReloadError = null;
                _post(() =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    Volatile.Write(ref _snapshot, fresh);
                    Changed?.Invoke(this, EventArgs.Empty);
                });
            }
            catch (OperationCanceledException error)
            {
                // A newer search replaced this one.
                LastReloadError = error;
            }
#pragma warning disable CA1031 // The loop is the only thing that refreshes the window: whatever a read throws, it must not die with its flag set.
            catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
            {
                // The store is closing (quit) or a read lost the race with a removal: look again shortly, a few times.
                LastReloadError = error;
                if (++failures <= MaxReloadRetries && !_disposed)
                {
                    await Task.Delay(RetryDelay, _time).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _dirty = true;
                    }
                }
            }

            // Coalescing: the first update after a quiet moment goes out at once; requests that arrive within the next CoalesceDelay
            // (a sync reports one status change after another) collapse into one trailing pass, so the window refreshes at most about
            // 7 times a second however often the services publish.
            if (!_disposed)
            {
                await Task.Delay(CoalesceDelay).ConfigureAwait(false);
            }

            lock (_gate)
            {
                if (!_dirty)
                {
                    _reloading = false;
                    return;
                }
            }
        }
    }

    /// <summary>The shortest time between two snapshots published to the window (see <see cref="ReloadLoopAsync"/>).</summary>
    internal static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(150);

    private async Task<Snapshot> BuildAsync(ThreadQuery? wanted, CancellationToken cancellationToken)
    {
        var accounts = await _services.RailAccountsAsync().ConfigureAwait(false);
        var ids = accounts.Select(account => account.Id).ToList();
        var mailboxes = await BuildMailboxesAsync(ids).ConfigureAwait(false);
        var labels = new Dictionary<AccountId, IReadOnlyList<SidebarLabel>>();
        foreach (var account in ids)
        {
            labels[account] = await BuildLabelsAsync(account).ConfigureAwait(false);
        }

        IReadOnlyList<ThreadRow> rows = [];
        if (wanted is not null)
        {
            rows = await BuildRowsAsync(wanted, ids, cancellationToken).ConfigureAwait(false);
        }

        return new Snapshot(accounts, mailboxes, labels, wanted, rows, _services.AggregateStatus(), _time.GetUtcNow());
    }

    private async Task<IReadOnlyList<MailboxItem>> BuildMailboxesAsync(IReadOnlyList<AccountId> accounts)
    {
        var stored = new Dictionary<AccountId, IReadOnlyDictionary<string, MailboxCount>>();
        foreach (var account in accounts)
        {
            stored[account] = await StoredCountsAsync(account).ConfigureAwait(false);
        }

        var items = new List<MailboxItem>();
        foreach (var mailbox in SystemMailboxInfo.All)
        {
            var counts = new List<AccountCount>();
            var stats = new List<AccountMailboxStats>();
            foreach (var account in accounts)
            {
                MailboxCount? known = mailbox.CountKey() is { } key && stored[account].TryGetValue(key, out var found) ? found : null;
                if (known is { } size)
                {
                    stats.Add(new AccountMailboxStats(account, size.Messages, size.Unread));
                }

                if (mailbox.ShowsPerAccountCounts())
                {
                    counts.Add(new AccountCount(account, await CountAsync(mailbox, account, known).ConfigureAwait(false)));
                }
            }

            items.Add(new MailboxItem(mailbox, counts) { Stats = stats });
        }

        return items;
    }

    private async Task<IReadOnlyDictionary<string, MailboxCount>> StoredCountsAsync(AccountId account)
    {
        try
        {
            return await _store.GetMailboxCountsAsync(account).ConfigureAwait(false);
        }
        catch (StoreException)
        {
            return new Dictionary<string, MailboxCount>();
        }
    }

    /// <summary>The server's number when it has answered (exact, not capped by what was downloaded); the local thread count until then.</summary>
    private async Task<int> CountAsync(SystemMailbox mailbox, AccountId account, MailboxCount? known)
    {
        if (known is { } size)
        {
            return mailbox.CountsUnread() ? size.Unread : size.Messages;
        }

        try
        {
            return mailbox switch
            {
                SystemMailbox.Inbox => (await _store.GetUnreadCountsAsync(account).ConfigureAwait(false)).GetValueOrDefault(SystemLabel.Inbox),
                SystemMailbox.Drafts => (await _store.GetDraftsAsync(account).ConfigureAwait(false)).Count,
                _ => 0,
            };
        }
        catch (StoreException)
        {
            return 0;
        }
    }

    private async Task<IReadOnlyList<SidebarLabel>> BuildLabelsAsync(AccountId account)
    {
        IReadOnlyDictionary<string, int> unread;
        IReadOnlyList<Label> all;
        IReadOnlyDictionary<string, MailboxCount> stored;
        try
        {
            unread = await _store.GetUnreadCountsAsync(account).ConfigureAwait(false);
            all = await _store.GetLabelsAsync(account).ConfigureAwait(false);
            stored = await _store.GetMailboxCountsAsync(account).ConfigureAwait(false);
        }
        catch (StoreException)
        {
            return [];
        }

        return
        [
            .. all.Where(label => label.Kind == LabelKind.User)
                .OrderBy(label => label.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(label =>
                {
                    var parts = label.Name.Split('/');
                    return new SidebarLabel(
                        account,
                        label.Id,
                        parts[^1],
                        label.ColorBackground,
                        parts.Length > 1 ? 1 : 0,
                        _services.Preferences.IsFavorite(label.Id, account),
                        stored.TryGetValue(label.Id, out var known) ? known.Unread : unread.GetValueOrDefault(label.Id),
                        stored.TryGetValue(label.Id, out var size) ? size.Messages : null);
                }),
        ];
    }

    public void SetFavorite(bool favorite, string label, AccountId account)
    {
        _services.Preferences.SetFavorite(favorite, label, account);
        _services.Hub.Publish([account]);
    }

    // Lists

    /// <summary>A mailbox or label was opened: fetches the first page of each account in scope that never read it.</summary>
    private async Task OpenAsync(ThreadQuery query)
    {
        if (query.IsSearch || LabelIdOf(query.Mailbox) is not { } labelId)
        {
            return;
        }

        var all = Accounts().Select(account => account.Id).ToList();
        foreach (var account in ScopeAccounts(query.Scope, all))
        {
            var key = account.Value + "|" + labelId;
            lock (_gate)
            {
                if (!_opened.Add(key))
                {
                    continue;
                }
            }

            try
            {
                if (_services.Sync(account) is { } sync && await sync.OpenMailboxAsync(labelId).ConfigureAwait(false) is { ThreadIds.Count: > 0 })
                {
                    _services.Hub.Publish([account]);
                }
            }
            catch (Exception error) when (error is Core.Imap.ImapException or Core.Sync.SyncException or OperationCanceledException)
            {
                // The failure shows in the account's footer; opening it again later tries again.
                lock (_gate)
                {
                    _ = _opened.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// Asks for one more page: raises this list's limit and, when the store has run out, downloads the next page of the mailbox for each
    /// account in scope.
    /// </summary>
    public void LoadMore(ThreadQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _ = LoadMoreAsync(query);
    }

    public async Task<bool> LoadMoreAsync(ThreadQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var key = LimitKey(query);
        int limit;
        lock (_gate)
        {
            if (query.IsSearch || !_loadingMore.Add(key))
            {
                return false;
            }

            limit = _limits.GetValueOrDefault(key, PageSize) + PageSize;
            _limits[key] = limit;
        }

        var more = false;
        try
        {
            var all = Accounts().Select(account => account.Id).ToList();
            foreach (var account in ScopeAccounts(query.Scope, all))
            {
                if (LabelIdOf(query.Mailbox) is not { } labelId)
                {
                    continue;
                }

                var mailbox = labelId == Core.Sync.SyntheticMailbox.AllMail ? StoreMailbox.AllMail(account) : StoreMailbox.ForLabel(account, labelId);
                var local = (await _store.GetThreadsAsync(mailbox, limit).ConfigureAwait(false)).Threads.Count;
                if (local >= limit)
                {
                    more = true;
                    continue;
                }

                if (_services.Sync(account) is { } sync)
                {
                    try
                    {
                        var page = await sync.LoadMoreAsync(labelId).ConfigureAwait(false);
                        more |= page.HasMore;

                        // An exhausted mailbox loads nothing: no update, or the list would reload for nothing every time it is scrolled to the end.
                        if (page.ThreadIds.Count > 0)
                        {
                            _services.Hub.Publish([account]);
                        }
                    }
                    catch (Exception error) when (error is Core.Imap.ImapException or Core.Sync.SyncException or OperationCanceledException)
                    {
                        more = true;
                    }
                }
                else
                {
                    more = true;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _ = _loadingMore.Remove(key);
                if (!more)
                {
                    _ = _exhausted.Add(key);
                }
            }

            RequestReload();
        }

        return more;
    }
}
