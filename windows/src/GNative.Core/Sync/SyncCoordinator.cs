using System.Threading.Channels;
using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Push;
using GNative.Core.Store;

namespace GNative.Core.Sync;

/// <summary>What the app shows about sync as a whole.</summary>
public sealed record GlobalSyncState
{
    /// <summary>Every account is offline (and there is at least one).</summary>
    public bool IsOffline { get; init; }

    /// <summary>Some account is running a cycle.</summary>
    public bool IsSyncing { get; init; }

    /// <summary>Some account needs a new sign-in.</summary>
    public bool NeedsLogin { get; init; }
}

/// <summary>What the coordinator needs to run an account: its Gmail client and, for push, a way to get the ID token.</summary>
/// <param name="Client">The account's Gmail client.</param>
/// <param name="IdToken">Supplies the Google ID token the relay checks (<c>forceRefresh</c>: the relay refused the previous one). <c>null</c> keeps push off for this account.</param>
/// <param name="Config">The engine's knobs; a <c>WatchTopic</c> turns push on (with a token provider).</param>
/// <param name="Avatars">Where the sync sends contact photos and sender addresses; <c>null</c> downloads no avatars.</param>
public sealed record AccountServices(GmailClient Client, PushTokenProvider? IdToken = null, SyncConfig? Config = null, IAvatarIngest? Avatars = null);

/// <summary>
/// Creates and tears down the per-account sync workers (and their push connections), merges their events and keeps the global state.
/// Quitting the app (<see cref="ShutdownAsync"/>) never calls <c>users.stop</c>: other devices on the same mailbox keep their push.
/// </summary>
public sealed class SyncCoordinator : IAsyncDisposable
{
    private static readonly TimeSpan JoinWait = TimeSpan.FromSeconds(10);

    private readonly MailStore _store;
    private readonly PushConfig _pushConfig;
    private readonly IPushTransport? _transport;
    private readonly string _deviceId;
    private readonly SyncClock _clock;
    private readonly TimeSpan _pushRestartAfter;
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
    /// <param name="deviceId">The stable id of this install, sent to the relay (<c>DeviceIdentity.StableId</c>).</param>
    /// <param name="transport">The push WebSocket opener; <c>null</c> is the real one.</param>
    /// <param name="pushConfig">The relay endpoint and timings.</param>
    /// <param name="clock">The engine's clock, shared with every account.</param>
    /// <param name="pushRestartAfter">How long after a push client stopped for good (the relay refused it) to try again; polling carries the account meanwhile.</param>
    public SyncCoordinator(
        MailStore store,
        string deviceId,
        IPushTransport? transport = null,
        PushConfig? pushConfig = null,
        SyncClock? clock = null,
        TimeSpan? pushRestartAfter = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(deviceId);
        _store = store;
        _deviceId = deviceId;
        _transport = transport;
        _pushConfig = pushConfig ?? new PushConfig();
        _clock = clock ?? SyncClock.System;
        _pushRestartAfter = pushRestartAfter ?? TimeSpan.FromSeconds(600);
    }

    private sealed class Entry
    {
        public required AccountSync Sync { get; init; }

        public PushClient? Push { get; init; }

        public List<Task> Tasks { get; } = [];

        public CancellationTokenSource Restarts { get; } = new();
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

        var config = services.Config ?? new SyncConfig();
        var sync = new AccountSync(account.Id, services.Client, _store, config, _clock, services.Avatars);
        PushClient? push = null;
        if (config.WatchTopic is not null && services.IdToken is { } idToken)
        {
            push = new PushClient(account.Email, _deviceId, idToken, _pushConfig, _transport);
        }

        var entry = new Entry { Sync = sync, Push = push };
        entry.Tasks.Add(Task.Run(() => ForwardEventsAsync(sync), CancellationToken.None));
        if (push is not null)
        {
            entry.Tasks.Add(Task.Run(() => FollowPushAsync(entry, push), CancellationToken.None));
        }

        lock (_gate)
        {
            _entries[account.Id] = entry;
            _statuses[account.Id] = new AccountSyncStatus.Idle(null);
        }

        sync.Start();
        push?.Start();
        PublishState();
        return sync;
    }

    /// <summary>
    /// Stops an account: its loop and push connection end, and (with <paramref name="purge"/>) its rows leave the store.
    /// <paramref name="stopWatch"/> also calls <c>users.stop</c>, which ends push for the whole mailbox and so for the user's other
    /// devices: only when the user asked for it.
    /// </summary>
    public async Task RemoveAsync(AccountId id, bool purge = false, bool stopWatch = false, CancellationToken cancellationToken = default)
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

        await entry.Restarts.CancelAsync().ConfigureAwait(false);
        if (entry.Push is not null)
        {
            await entry.Push.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        await entry.Sync.StopAsync(stopWatch, cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.WhenAll(entry.Tasks).WaitAsync(JoinWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The forwarding tasks end with their streams; stopping does not wait longer.
        }

        entry.Restarts.Dispose();
        if (purge)
        {
            await BestEffort.TryAsync(() => _store.RemoveAccountAsync(id, cancellationToken)).ConfigureAwait(false);
        }

        PublishState();
    }

    /// <summary>Stops everything (app quit). Never calls <c>users.stop</c>: other devices on the same mailbox keep their push.</summary>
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

    /// <summary>The network changed or the PC woke: reconnect push without backoff and sync.</summary>
    public async Task SystemEventAsync(SystemEvent systemEvent)
    {
        _ = systemEvent;
        foreach (var entry in Snapshot())
        {
            if (entry.Push is not null)
            {
                await entry.Push.ReconnectNowAsync().ConfigureAwait(false);
            }

            entry.Sync.Wake();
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

    private async Task FollowPushAsync(Entry entry, PushClient push)
    {
        await foreach (var signal in push.Signals.ReadAllAsync().ConfigureAwait(false))
        {
            switch (signal)
            {
                case PushSignal.Ready:
                    entry.Sync.PushReady();
                    break;
                case PushSignal.Changed:
                    entry.Sync.PushChanged();
                    break;
                case PushSignal.StateChanged { State: PushState.Connected }:
                    break;
                case PushSignal.StateChanged { State: PushState.Stopped stopped } when stopped.Reason.Kind != PushStopKind.Stopped:
                    entry.Sync.PushDisconnected();

                    // The relay refused the client for good (or another install took the device id): try again later, as the Mac
                    // does. Polling carries the account meanwhile. A stop we asked for is no reason to restart.
                    _ = Task.Run(() => RestartLaterAsync(entry, push), CancellationToken.None);
                    break;
                case PushSignal.StateChanged:
                    entry.Sync.PushDisconnected();
                    break;
            }
        }
    }

    private async Task RestartLaterAsync(Entry entry, PushClient push)
    {
        try
        {
            await _clock.SleepAsync(_pushRestartAfter, entry.Restarts.Token).ConfigureAwait(false);
            if (!entry.Restarts.IsCancellationRequested)
            {
                push.Start();
            }
        }
        catch (OperationCanceledException)
        {
            // The account was removed: nothing to restart.
        }
        catch (ObjectDisposedException)
        {
            // The account was removed while this timer ran.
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
