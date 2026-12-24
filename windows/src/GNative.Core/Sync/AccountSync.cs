using System.Threading.Channels;
using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

/// <summary>
/// Keeps one account's rows in the store up to date with Gmail, and replays the user's actions to it.
/// One worker per account (the equivalent of the Swift <c>actor</c>): the store and the API client are scoped to the account, so two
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
    private DateTimeOffset? _lastContactsSync;
    private DateTimeOffset? _lastDraftsSync;
    private DateTimeOffset? _lastWatchAttempt;
    private DateTimeOffset? _lastWatch;
    private bool _pushConnected;

    public AccountSync(
        AccountId accountId,
        GmailClient client,
        MailStore store,
        SyncConfig? config = null,
        SyncClock? clock = null,
        IAvatarIngest? avatars = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(store);
        AccountId = accountId;
        Client = client;
        Store = store;
        Config = config ?? new SyncConfig();
        Clock = clock ?? SyncClock.System;
        _avatars = avatars;
        _heartbeat = new Heartbeat(Clock.Now);
    }

    public AccountId AccountId { get; }

    /// <summary>What the account reports to the UI, in order. One reader only; it completes after <see cref="StopAsync"/>.</summary>
    public ChannelReader<SyncEvent> Events => _events.Reader;

    internal GmailClient Client { get; }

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

    public bool PushConnected
    {
        get
        {
            lock (_gate)
            {
                return _pushConnected;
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

            Client.SetQuotaObserver(QuotaChanged);
            _runner = Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
        }
    }

    /// <summary>
    /// Stops the loop and finishes <see cref="Events"/>. <paramref name="stopWatch"/>: also tell Gmail to stop pushing for the whole
    /// mailbox (<c>users.stop</c>, which reaches the user's other devices too). Only the user removing the account may ask for it;
    /// quitting the app never does.
    /// </summary>
    public async Task StopAsync(bool stopWatch = false, CancellationToken cancellationToken = default)
    {
        Task? runner;
        Task? prefetch;
        lock (_gate)
        {
            _stopped = true;
            runner = _runner;
            prefetch = _prefetchTask;
            _runner = null;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        ResumeWaiter(woken: false);
        await WaitBoundedAsync(runner, cancellationToken).ConfigureAwait(false);
        await WaitBoundedAsync(prefetch, cancellationToken).ConfigureAwait(false);
        await WaitBoundedAsync(AvatarChain(), cancellationToken).ConfigureAwait(false);
        Client.SetQuotaObserver(null);
        if (stopWatch && Config.WatchTopic is not null)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(StopWait);
            await BestEffort.TryAsync(() => Client.StopWatchAsync(limit.Token)).ConfigureAwait(false);
        }

        _events.Writer.TryComplete();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Asks the loop to run a cycle as soon as possible.</summary>
    public void Wake()
    {
        lock (_gate)
        {
            if (_waiter is null)
            {
                _wakePending = true;
                return;
            }
        }

        ResumeWaiter(woken: true);
    }

    /// <summary>The relay accepted the push connection: notices sent while it was down are lost, so recover now.</summary>
    public void PushReady()
    {
        lock (_gate)
        {
            _pushConnected = true;
        }

        Wake();
    }

    /// <summary>The relay says the mailbox changed.</summary>
    public void PushChanged() => Wake();

    public void PushDisconnected()
    {
        lock (_gate)
        {
            _pushConnected = false;
        }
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

    /// <summary>The quota governor's state changed: told to the footer.</summary>
    private void QuotaChanged(QuotaWait state) => Emit(state.Kind switch
    {
        QuotaWaitKind.Slow => new SyncEventKind.Waiting(new SyncWaiting.Slow()),
        QuotaWaitKind.Cooldown => new SyncEventKind.Waiting(new SyncWaiting.Cooldown(Clock.Now().AddSeconds(state.Remaining))),
        _ => new SyncEventKind.Waiting(new SyncWaiting.None()),
    });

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
                var timeout = await NextTimeoutAsync(cancellationToken).ConfigureAwait(false);

                // Only the poll timer makes the next cycle quiet; a wake (an action, push, a refresh) is something the UI should see.
                quiet = !await WaitForWakeAsync(timeout, cancellationToken).ConfigureAwait(false);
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
