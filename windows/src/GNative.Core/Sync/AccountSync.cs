using System.Threading.Channels;
using GNative.Core.Imap;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

/// <summary>
/// Keeps one account's rows in the store up to date with Gmail over IMAP, and replays the user's actions (and sends) to it.
/// One worker per account (the equivalent of the Swift <c>actor</c>): the store and the server are scoped to the account, so two
/// workers never touch each other's rows. Every event it emits carries its <see cref="AccountId"/>. It never touches the UI: the app
/// reads <see cref="Events"/> and decides what to show.
/// </summary>
/// <remarks>
/// Shared state is a handful of fields guarded by <c>_gate</c> in short sections that never await; the work around them is plain
/// async code, so a page load, an action or a conversation opening can run while a cycle is in flight, as with a re-entrant actor.
/// </remarks>
public sealed partial class AccountSync : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Channel<SyncEvent> _events = Channel.CreateUnbounded<SyncEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stop = new();
    private readonly IAvatarIngest? _avatars;
    private readonly Heartbeat _heartbeat;

    /// <summary>A wake that arrived while no one was waiting (several collapse into one).</summary>
    private bool _wakePending;

    /// <summary>The run loop, asleep until a wake or its timer.</summary>
    private TaskCompletionSource<bool>? _waiter;
    private CancellationTokenSource? _waitTimer;
    private Task? _runner;
    private bool _stopped;
    private bool _cycleRunning;
    private bool _rerunRequested;

    /// <summary>Changes whenever a cycle starts or is abandoned: a cycle that was given up on never writes a status afterwards.</summary>
    private int _cycleGeneration;
    private AccountSyncStatus _status = new AccountSyncStatus.Idle(null);
    private DateTimeOffset? _lastSync;
    private int _flushFailures;

    /// <summary>A timer-driven cycle that has not shown itself yet: it stays silent unless it finds something to do (see <see cref="RevealCycle"/>).</summary>
    private bool _quietCycle;
    private DateTimeOffset? _lastJournalPrune;
    private DateTimeOffset? _lastDraftsSync;
    private DateTimeOffset? _lastSweep;
    private DateTimeOffset? _lastCountsRefresh;
    private DateTimeOffset? _lastLabelCountsRefresh;
    private MailboxNames _names = new();

    /// <summary>Messages in All Mail as of the last SELECT (the total of the backfill's progress).</summary>
    private int _allMailCount;
    private Task? _backfillTask;
    private Task? _idleTask;

    /// <summary>The wake that ended the wait came from IDLE: the cycle stays quiet unless it finds something.</summary>
    private bool _wakeIsQuiet;

    /// <summary>The next sweep must run (a UIDVALIDITY change, an action that moved messages out of All Mail).</summary>
    private bool _sweepRequested;

    public AccountSync(
        AccountId accountId,
        IGmailServer server,
        IMailSubmitting submitter,
        MailStore store,
        SyncConfig? config = null,
        SyncClock? clock = null,
        IAvatarIngest? avatars = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(submitter);
        ArgumentNullException.ThrowIfNull(store);
        AccountId = accountId;
        Server = server;
        Submitter = submitter;
        Store = store;
        Config = config ?? new SyncConfig();
        Clock = clock ?? SyncClock.System;
        _avatars = avatars;
        _heartbeat = new Heartbeat(Clock.Now);
    }

    public AccountId AccountId { get; }

    /// <summary>What the account reports to the UI, in order. One reader only; it completes after <see cref="StopAsync"/>.</summary>
    public ChannelReader<SyncEvent> Events => _events.Reader;

    internal IGmailServer Server { get; }

    internal IMailSubmitting Submitter { get; }

    /// <summary>The special-use mailboxes (from LIST; Gmail's English names until the first LIST).</summary>
    internal MailboxNames Names
    {
        get
        {
            lock (_gate)
            {
                return _names;
            }
        }
    }

    internal MailStore Store { get; }

    internal SyncConfig Config { get; }

    internal SyncClock Clock { get; }

    public AccountSyncStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public DateTimeOffset? LastSync
    {
        get
        {
            lock (_gate)
            {
                return _lastSync;
            }
        }
    }

    internal bool CycleRunning
    {
        get
        {
            lock (_gate)
            {
                return _cycleRunning;
            }
        }
    }

    internal int FlushFailures
    {
        get
        {
            lock (_gate)
            {
                return _flushFailures;
            }
        }
    }

    /// <summary><see cref="Events"/> as an async sequence, for <c>await foreach</c>.</summary>
    public IAsyncEnumerable<SyncEvent> ReadEventsAsync(CancellationToken cancellationToken = default) =>
        _events.Reader.ReadAllAsync(cancellationToken);

    // MARK: Lifecycle

    /// <summary>Starts the background loop: a cycle now, then one every poll interval, on a wake, or when something falls due.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_runner is not null || _stopped)
            {
                return;
            }

            _runner = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
        }
    }

    /// <summary>Stops the loop and finishes <see cref="Events"/>. The server connections are closed (nothing is told to the other devices).</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? runner;
        Task? prefetch;
        Task? backfill;
        Task? idle;
        lock (_gate)
        {
            _stopped = true;
            runner = _runner;
            prefetch = _prefetchTask;
            backfill = _backfillTask;
            idle = _idleTask;
            _runner = null;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        ResumeWaiter(woken: false);
        await WaitBoundedAsync(runner, cancellationToken).ConfigureAwait(false);
        await WaitBoundedAsync(prefetch, cancellationToken).ConfigureAwait(false);
        await WaitBoundedAsync(backfill, cancellationToken).ConfigureAwait(false);
        await WaitBoundedAsync(idle, cancellationToken).ConfigureAwait(false);
        await WaitBoundedAsync(AvatarChain(), cancellationToken).ConfigureAwait(false);
        await BestEffort.TryAsync(() => Server.CloseAsync()).ConfigureAwait(false);
        _events.Writer.TryComplete();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Asks the loop to run a cycle as soon as possible.</summary>
    public void Wake()
    {
        lock (_gate)
        {
            _wakeIsQuiet = false;
            if (_waiter is null)
            {
                _wakePending = true;
                return;
            }
        }

        ResumeWaiter(woken: true);
    }

    /// <summary>IDLE saw the mailbox change: a quiet cycle (it shows itself only when it finds something).</summary>
    internal void IdleChanged()
    {
        lock (_gate)
        {
            if (_waiter is null)
            {
                if (!_wakePending)
                {
                    _wakeIsQuiet = true;
                    _wakePending = true;
                }

                return;
            }

            _wakeIsQuiet = true;
        }

        ResumeWaiter(woken: true);
    }

    /// <summary>The network changed or the PC woke: the connections are probably dead, so they are reopened, and a cycle runs now.</summary>
    public async Task ReconnectAsync(CancellationToken cancellationToken = default)
    {
        await BestEffort.TryAsync(() => Server.CloseAsync()).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        Wake();
    }

    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(10);

    private static async Task WaitBoundedAsync(Task? task, CancellationToken cancellationToken)
    {
        if (task is null)
        {
            return;
        }

        try
        {
            await task.WaitAsync(StopWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The task is cancelled and winds down on its own; stopping does not wait longer.
        }
        catch (OperationCanceledException)
        {
            // The caller gave up waiting.
        }
    }

    internal void Emit(SyncEventKind kind) => _events.Writer.TryWrite(new SyncEvent(AccountId, kind));

    internal void Log(string line) => Config.Log?.Invoke(line);

    internal void SetStatus(AccountSyncStatus next)
    {
        lock (_gate)
        {
            if (next == _status)
            {
                return;
            }

            _status = next;
            Emit(new SyncEventKind.Status(next));
        }
    }

    // MARK: Loop

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await BestEffort.TryAsync(() => Store.RecoverInFlightOperationsAsync(cancellationToken)).ConfigureAwait(false);
            await BestEffort.TryAsync(() => Store.RecoverInterruptedSendsAsync(cancellationToken)).ConfigureAwait(false);
            var quiet = false;
            while (!cancellationToken.IsCancellationRequested)
            {
                await SyncNowAsync(quiet, cancellationToken).ConfigureAwait(false);
                StartPrefetch();
                StartIdle();
                var timeout = await NextTimeoutAsync(cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    _wakeIsQuiet = false;
                }

                // Only the poll timer and IDLE make the next cycle quiet; a wake (an action, a refresh) is something the UI should see.
                var woken = await WaitForWakeAsync(timeout, cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    quiet = !woken || _wakeIsQuiet;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    /// <summary>Sleeps until a wake or <paramref name="timeout"/>; returns whether a wake ended the wait (<c>false</c>: the timeout did).</summary>
    private async Task<bool> WaitForWakeAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        TaskCompletionSource<bool> waiter;
        lock (_gate)
        {
            if (_wakePending)
            {
                _wakePending = false;
                return true;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiter = waiter;
            var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _waitTimer = timer;
            _ = Task.Run(
                async () =>
                {
                    try
                    {
                        await Clock.SleepAsync(timeout, timer.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    if (!timer.IsCancellationRequested)
                    {
                        ResumeWaiter(woken: false, expected: waiter);
                    }
                },
                CancellationToken.None);
        }

        using var registration = cancellationToken.Register(() => ResumeWaiter(woken: false, expected: waiter));
        return await waiter.Task.ConfigureAwait(false);
    }

    private void ResumeWaiter(bool woken, TaskCompletionSource<bool>? expected = null)
    {
        TaskCompletionSource<bool>? waiter;
        CancellationTokenSource? timer;
        lock (_gate)
        {
            if (_waiter is null || (expected is not null && !ReferenceEquals(_waiter, expected)))
            {
                return;
            }

            waiter = _waiter;
            timer = _waitTimer;
            _waiter = null;
            _waitTimer = null;
        }

        timer?.Cancel();
        waiter.TrySetResult(woken);
    }

    /// <summary>The poll interval, or sooner when a queued action, send, snooze or schedule falls due before it.</summary>
    internal async Task<TimeSpan> NextTimeoutAsync(CancellationToken cancellationToken = default)
    {
        var timeout = Config.PollInterval;
        var now = Clock.Now();
        var due = new List<DateTimeOffset>();
        if (await BestEffort.TryAsync(() => Store.GetSendsAsync(AccountId, [OutboxState.Pending], cancellationToken)).ConfigureAwait(false) is { } sends)
        {
            due.AddRange(sends.Select(send => send.SendAt));
        }

        if (await BestEffort.TryAsync(() => Store.GetSnoozesAsync(AccountId, cancellationToken)).ConfigureAwait(false) is { } snoozes)
        {
            due.AddRange(snoozes.Select(snooze => snooze.Until));
        }

        if (await BestEffort.TryAsync(() => Store.GetPendingOperationsAsync(AccountId, cancellationToken)).ConfigureAwait(false) is { } operations)
        {
            due.AddRange(operations.Select(operation => operation.CreatedAt + Config.FlushDelay));

            // The upload backoff only matters while something waits to be uploaded: a failure count left over from an action that is
            // gone (undone, reverted) must not keep an idle account cycling every couple of seconds.
            var failures = FlushFailures;
            if (failures > 0 && operations.Count > 0)
            {
                timeout = TimeSpan.FromTicks(Math.Min(timeout.Ticks, Backoff(Config.FlushBackoff, Config.MaxFlushBackoff, failures).Ticks));
            }
        }

        if (due.Count > 0)
        {
            var soonest = due.Min() - now;
            var wait = soonest > MinimumWait ? soonest : MinimumWait;
            timeout = wait < timeout ? wait : timeout;
        }

        return timeout;
    }

    private static readonly TimeSpan MinimumWait = TimeSpan.FromMilliseconds(50);

    internal static TimeSpan Backoff(TimeSpan baseDelay, TimeSpan maximum, int failures)
    {
        var scaled = baseDelay.TotalSeconds * Math.Pow(2, Math.Max(failures - 1, 0));
        return TimeSpan.FromSeconds(Math.Min(maximum.TotalSeconds, scaled));
    }
}
