using System.Threading.Channels;
using GNative.Core.Imap;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

/// <summary>What the app shows about sync as a whole.</summary>
public sealed record GlobalSyncState
{
    /// <summary>Every account is offline (and there is at least one).</summary>
    public bool IsOffline { get; init; }

    /// <summary>Some account is running a cycle.</summary>
    public bool IsSyncing { get; init; }

    /// <summary>Some account needs a new app password.</summary>
    public bool NeedsLogin { get; init; }
}

/// <summary>What the coordinator needs to run an account: its IMAP and SMTP sides.</summary>
/// <param name="Server">The account's IMAP server.</param>
/// <param name="Submitter">The account's submission server.</param>
/// <param name="Config">The engine's knobs.</param>
/// <param name="Avatars">Where the sync sends sender addresses; <c>null</c> downloads no avatars.</param>
public sealed record AccountServices(IGmailServer Server, IMailSubmitting Submitter, SyncConfig? Config = null, IAvatarIngest? Avatars = null);

/// <summary>
/// Creates and tears down the per-account sync workers, merges their events and keeps the global state. Quitting the app
/// (<see cref="ShutdownAsync"/>) only closes this device's connections: other devices on the same mailbox are not told anything.
/// </summary>
public sealed class SyncCoordinator : IAsyncDisposable
{
    private static readonly TimeSpan JoinWait = TimeSpan.FromSeconds(10);

    private readonly MailStore _store;
    private readonly SyncClock _clock;
    private readonly object _gate = new();
    private readonly Channel<SyncEvent> _events = Channel.CreateUnbounded<SyncEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<GlobalSyncState> _states = Channel.CreateBounded<GlobalSyncState>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly Dictionary<AccountId, Entry> _entries = [];
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];
    private GlobalSyncState _lastState = new();
    private CancellationTokenSource? _monitor;
    private Task? _monitorTask;

    /// <param name="store">The shared store (each worker only touches its own account's rows).</param>
    /// <param name="clock">The engine's clock, shared with every account.</param>
    public SyncCoordinator(MailStore store, SyncClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? SyncClock.System;
    }

    private sealed class Entry
    {
        public required AccountSync Sync { get; init; }

        public required Task Forwarding { get; init; }
    }

    /// <summary>Every account's events, merged. Each carries its account. One reader only; it completes after <see cref="ShutdownAsync"/>.</summary>
    public ChannelReader<SyncEvent> Events => _events.Reader;

    /// <summary>The global state each time it changes (only the newest is kept for a slow reader).</summary>
    public ChannelReader<GlobalSyncState> GlobalStates => _states.Reader;

    public IReadOnlyList<AccountId> AccountIds
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Keys.Order()];
            }
        }
    }

    public GlobalSyncState State
    {
        get
        {
            lock (_gate)
            {
                return _lastState;
            }
        }
    }

    public AccountSync? SyncFor(AccountId id)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(id, out var entry) ? entry.Sync : null;
        }
    }

    // MARK: Accounts

    /// <summary>Starts syncing an account (replacing a running worker for the same id). The account must exist in the store.</summary>
    public async Task<AccountSync> AddAsync(Account account, AccountServices services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(services);
        bool exists;
        lock (_gate)
        {
            exists = _entries.ContainsKey(account.Id);
        }

        if (exists)
        {
            await RemoveAsync(account.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var sync = new AccountSync(account.Id, services.Server, services.Submitter, _store, services.Config ?? new SyncConfig(), _clock, services.Avatars);
        var entry = new Entry { Sync = sync, Forwarding = Task.Run(() => ForwardEventsAsync(sync), CancellationToken.None) };
        lock (_gate)
        {
            _entries[account.Id] = entry;
            _statuses[account.Id] = new AccountSyncStatus.Idle(null);
        }

        sync.Start();
        PublishState();
        return sync;
    }

    /// <summary>Stops an account: its loop and connections end, and (with <paramref name="purge"/>) its rows leave the store.</summary>
    public async Task RemoveAsync(AccountId id, bool purge = false, CancellationToken cancellationToken = default)
    {
        Entry? entry;
        lock (_gate)
        {
            if (!_entries.Remove(id, out entry))
            {
                return;
            }

            _statuses.Remove(id);
        }

        await entry.Sync.StopAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await entry.Forwarding.WaitAsync(JoinWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The forwarding tasks end with their streams; stopping does not wait longer.
        }

        if (purge)
        {
            await BestEffort.TryAsync(() => _store.RemoveAccountAsync(id, cancellationToken)).ConfigureAwait(false);
        }

        PublishState();
    }

    /// <summary>Stops everything (app quit): only this device's connections close.</summary>
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? monitor;
        Task? monitorTask;
        lock (_gate)
        {
            monitor = _monitor;
            monitorTask = _monitorTask;
            _monitor = null;
            _monitorTask = null;
        }

        if (monitor is not null)
        {
            await monitor.CancelAsync().ConfigureAwait(false);
            if (monitorTask is not null)
            {
                await monitorTask.WaitAsync(JoinWait, cancellationToken).ConfigureAwait(false);
            }

            monitor.Dispose();
        }

        foreach (var id in AccountIds)
        {
            await RemoveAsync(id, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        _events.Writer.TryComplete();
        _states.Writer.TryComplete();
    }

    public async ValueTask DisposeAsync() => await ShutdownAsync().ConfigureAwait(false);

    // MARK: Triggers

    /// <summary>Runs a cycle on every account now.</summary>
    public void SyncAll()
    {
        foreach (var entry in Snapshot())
        {
            entry.Sync.Wake();
        }
    }

    /// <summary>The network changed or the PC woke: the connections are probably dead, so they are reopened, and every account syncs.</summary>
    public async Task SystemEventAsync(SystemEvent systemEvent, CancellationToken cancellationToken = default)
    {
        _ = systemEvent;
        foreach (var entry in Snapshot())
        {
            await entry.Sync.ReconnectAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Follows network and wake-from-sleep events the shell publishes into <paramref name="source"/>; bursts become one reaction after
    /// <paramref name="settle"/>.
    /// </summary>
    public void StartMonitoringSystem(SystemEventSource source, TimeSpan? settle = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (_monitor is not null)
            {
                return;
            }

            var monitor = new CancellationTokenSource();
            _monitor = monitor;
            _monitorTask = Task.Run(
                () => SystemEventPump.RunAsync(
                    source.Events,
                    async events =>
                    {
                        foreach (var systemEvent in events)
                        {
                            await SystemEventAsync(systemEvent).ConfigureAwait(false);
                        }
                    },
                    settle ?? TimeSpan.FromMilliseconds(500),
                    sleeper: null,
                    monitor.Token),
                CancellationToken.None);
        }
    }

    // MARK: Internals

    private List<Entry> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries.Values];
        }
    }

    private async Task ForwardEventsAsync(AccountSync sync)
    {
        await foreach (var syncEvent in sync.ReadEventsAsync().ConfigureAwait(false))
        {
            Forward(syncEvent);
        }
    }

    private void Forward(SyncEvent syncEvent)
    {
        var publish = false;
        lock (_gate)
        {
            if (syncEvent.Kind is SyncEventKind.Status status && _entries.ContainsKey(syncEvent.AccountId))
            {
                _statuses[syncEvent.AccountId] = status.Value;
                publish = true;
            }
        }

        if (publish)
        {
            PublishState();
        }

        _events.Writer.TryWrite(syncEvent);
    }

    private void PublishState()
    {
        lock (_gate)
        {
            var all = _statuses.Values.ToList();
            var next = new GlobalSyncState
            {
                IsOffline = all.Count > 0 && all.All(status => status is AccountSyncStatus.Offline),
                IsSyncing = all.Any(status => status is AccountSyncStatus.Syncing),
                NeedsLogin = all.Any(status => status is AccountSyncStatus.LoginExpired),
            };
            if (next == _lastState)
            {
                return;
            }

            _lastState = next;
            _states.Writer.TryWrite(next);
        }
    }
}
