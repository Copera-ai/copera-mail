namespace GNative.Core.Sync;

/// <summary>The engine's clock, injectable for tests: the time and an awaitable sleep. Never a global.</summary>
public sealed class SyncClock
{
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _sleep;

    public SyncClock(Func<DateTimeOffset> now, Func<TimeSpan, CancellationToken, Task> sleep)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(sleep);
        _now = now;
        _sleep = sleep;
    }

    /// <summary>The wall clock and <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    public static SyncClock System { get; } = new(
        () => DateTimeOffset.UtcNow,
        (delay, token) => delay > TimeSpan.Zero ? Task.Delay(delay, token) : Task.CompletedTask);

    public DateTimeOffset Now() => _now();

    public Task SleepAsync(TimeSpan delay, CancellationToken cancellationToken) => _sleep(delay, cancellationToken);
}

/// <summary>
/// The last time an operation did something (an event, a thread stored). A watchdog uses it to tell "slow" from "stuck".
/// Safe to touch from any thread.
/// </summary>
public sealed class Heartbeat
{
    private readonly Func<DateTimeOffset> _now;
    private long _lastTicks;

    public Heartbeat(Func<DateTimeOffset> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        _now = now;
        _lastTicks = now().UtcTicks;
    }

    public void Beat() => Interlocked.Exchange(ref _lastTicks, _now().UtcTicks);

    public TimeSpan IdleTime => TimeSpan.FromTicks(_now().UtcTicks - Interlocked.Read(ref _lastTicks));
}

/// <summary>Runs an operation under a deadline that the caller gets back even when the operation ignores cancellation.</summary>
public static class SyncDeadline
{
    private static readonly TimeSpan AbandonGrace = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Runs <paramref name="operation"/>; if it has not finished after <paramref name="limit"/> (or, with a <paramref name="heartbeat"/>,
    /// has done nothing for that long) its token is cancelled and <see cref="SyncException"/> (<see cref="SyncErrorKind.TimedOut"/>) is thrown.
    /// The caller gets control back even when the operation never returns: the stuck task is abandoned, not awaited. Cancelling
    /// <paramref name="cancellationToken"/> also returns at once, with <see cref="OperationCanceledException"/>.
    /// </summary>
    public static async Task<T> RunAsync<T>(
        SyncClock clock,
        TimeSpan limit,
        Heartbeat? heartbeat,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        var race = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workCts = new CancellationTokenSource();
        var started = clock.Now();
        var work = Task.Run(
            async () =>
            {
                try
                {
                    race.TrySetResult(await operation(workCts.Token).ConfigureAwait(false));
                }
                catch (OperationCanceledException)
                {
                    race.TrySetCanceled();
                }
#pragma warning disable CA1031 // The error belongs to the caller of the race: it is handed over, not handled here.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    race.TrySetException(error);
                }
            },
            CancellationToken.None);

        // Real sleeps for the polling, the engine's clock for the measuring: tests that move the clock by hand decide when a deadline
        // passes, and the engine's own sleeps are not disturbed.
        var poll = TimeSpan.FromTicks(Math.Clamp(limit.Ticks / 4, TimeSpan.FromMilliseconds(10).Ticks, TimeSpan.FromSeconds(5).Ticks));
        _ = Task.Run(
            async () =>
            {
                while (!workCts.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(poll, workCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    var waited = heartbeat?.IdleTime ?? clock.Now() - started;
                    if (waited >= limit)
                    {
                        race.TrySetException(SyncException.TimedOut());
                        return;
                    }
                }
            },
            CancellationToken.None);

        using var registration = cancellationToken.Register(() => race.TrySetCanceled(cancellationToken));
        try
        {
            return await race.Task.ConfigureAwait(false);
        }
        finally
        {
            await workCts.CancelAsync().ConfigureAwait(false);

            // A cooperative operation ends within moments of its token being cancelled; waiting briefly keeps it from touching the
            // store after the caller (a stopping account) has moved on. One that ignores cancellation is abandoned after the grace.
            if (!work.IsCompleted)
            {
                await Task.WhenAny(work, Task.Delay(AbandonGrace, CancellationToken.None)).ConfigureAwait(false);
            }

            _ = work.ContinueWith(_ => workCts.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }
}

/// <summary>Errors of the sync engine itself (Gmail's are <c>GmailException</c>).</summary>
public enum SyncErrorKind
{
    Invalid,
    MissingHistoryId,
    AccountNotFound,

    /// <summary>An operation did not finish (or show any sign of life) in its time; it was abandoned so the UI never waits on it for good.</summary>
    TimedOut,
}

public sealed class SyncException : Exception
{
    private SyncException(SyncErrorKind kind, string message)
        : base(message)
    {
        Kind = kind;
    }

    public SyncErrorKind Kind { get; }

    public static SyncException Invalid(string reason) => new(SyncErrorKind.Invalid, reason);

    public static SyncException MissingHistoryId() => new(SyncErrorKind.MissingHistoryId, "Gmail returned no history id");

    public static SyncException AccountNotFound() => new(SyncErrorKind.AccountNotFound, "the account is not in the store");

    public static SyncException TimedOut() => new(SyncErrorKind.TimedOut, "the operation timed out");
}
