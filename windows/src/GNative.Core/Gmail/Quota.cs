namespace GNative.Core.Gmail;

/// <summary>
/// Quota units per method (https://developers.google.com/gmail/api/reference/quota). A batch costs the sum of its calls.
/// <c>get</c> calls cost three times more for <c>full</c>, <c>raw</c> and drafts' content than for <c>metadata</c> and <c>minimal</c>:
/// use <see cref="MessagesGetFor"/> and friends, never the bare constants, for a request's cost.
/// </summary>
public static class GmailCost
{
    public const int GetProfile = 1;
    public const int LabelsList = 1;
    public const int LabelsGet = 1;
    public const int LabelsWrite = 5;
    public const int MessagesList = 5;
    public const int MessagesGet = 20;
    public const int MessagesGetFull = 60;
    public const int MessagesModify = 5;
    public const int MessagesBatchModify = 50;
    public const int MessagesTrash = 20;
    public const int MessagesUntrash = 5;
    public const int MessagesSend = 100;
    public const int MessagesInsert = 25;
    public const int AttachmentsGet = 20;
    public const int ThreadsList = 10;
    public const int ThreadsGet = 40;
    public const int ThreadsGetFull = 120;
    public const int ThreadsModify = 10;
    public const int HistoryList = 2;
    public const int DraftsCreate = 10;
    public const int DraftsUpdate = 15;
    public const int DraftsSend = 100;
    public const int DraftsDelete = 10;
    public const int DraftsList = 5;
    public const int DraftsGet = 20;
    public const int DraftsGetFull = 60;
    public const int SendAsList = 1;
    public const int FiltersList = 1;
    public const int FiltersWrite = 5;
    public const int Watch = 100;
    public const int Stop = 50;

    /// <summary><c>messages.get</c>: 20 units for <c>metadata</c> and <c>minimal</c>, 60 for <c>full</c> and <c>raw</c>.</summary>
    public static int MessagesGetFor(MessageFormat format) => format.IsHeavy() ? MessagesGetFull : MessagesGet;

    /// <summary><c>threads.get</c>: 40 units for <c>metadata</c> and <c>minimal</c>, 120 for <c>full</c>.</summary>
    public static int ThreadsGetFor(MessageFormat format) => format.IsHeavy() ? ThreadsGetFull : ThreadsGet;

    /// <summary><c>drafts.get</c>: 20 units for <c>metadata</c> and <c>minimal</c>, 60 for <c>full</c> and <c>raw</c>.</summary>
    public static int DraftsGetFor(MessageFormat format) => format.IsHeavy() ? DraftsGetFull : DraftsGet;
}

public sealed record QuotaConfig
{
    /// <summary>Google allows 6,000 units per minute per user and project (403 "User rate limit exceeded", also 429); the client aims at 90%.</summary>
    public const int UserLimitPerMinute = 6_000;

    public QuotaConfig(int unitsPerMinute, int burstUnits)
    {
        UnitsPerMinute = Math.Max(1, unitsPerMinute);
        BurstUnits = Math.Max(1, burstUnits);
    }

    public static QuotaConfig Production { get; } = new(5_400, 1_500);

    public int UnitsPerMinute { get; }

    /// <summary>Units that may pass at once after an idle period (a first page of 37 metadata threads).</summary>
    public int BurstUnits { get; }

    /// <summary>At most this many units pass in any 60 s window. The burst is allowed to exceed the minute limit for a moment: Google averages.</summary>
    public int MaxUnitsPerWindow => UnitsPerMinute + BurstUnits;
}

public enum QuotaWaitKind
{
    None,

    /// <summary>A call has been asleep for a few seconds waiting for its turn.</summary>
    Slow,

    /// <summary>Gmail answered "rate limit exceeded": every call of the account waits until the cooldown is over.</summary>
    Cooldown,
}

/// <summary>What the quota is making calls do right now, for the footer.</summary>
public readonly record struct QuotaWait(QuotaWaitKind Kind, double Remaining = 0)
{
    public static QuotaWait None { get; } = new(QuotaWaitKind.None);

    public static QuotaWait Slow { get; } = new(QuotaWaitKind.Slow);

    public static QuotaWait Cooldown(double remaining) => new(QuotaWaitKind.Cooldown, remaining);
}

/// <summary>
/// Who is asking: a sync cycle or an action (<see cref="Interactive"/>), a page download (<see cref="Bulk"/>), or the prefetch of bodies
/// nobody asked for yet (<see cref="Background"/>, the lowest lane).
/// </summary>
public enum QuotaLane
{
    Interactive = 0,
    Bulk,
    Background,
}

/// <summary>
/// The lane of the calls made inside <see cref="RunAsync(QuotaLane, Func{Task})"/> (the equivalent of the Swift task-local). It flows with the
/// async execution context, never across unrelated work, so it is not shared mutable state.
/// </summary>
public static class QuotaLanes
{
    private static readonly AsyncLocal<QuotaLane> Slot = new();

    public static QuotaLane Current => Slot.Value;

    public static async Task RunAsync(QuotaLane lane, Func<Task> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var previous = Slot.Value;
        Slot.Value = lane;
        try
        {
            await body().ConfigureAwait(false);
        }
        finally
        {
            Slot.Value = previous;
        }
    }

    public static async Task<T> RunAsync<T>(QuotaLane lane, Func<Task<T>> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var previous = Slot.Value;
        Slot.Value = lane;
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            Slot.Value = previous;
        }
    }
}

/// <summary>
/// Per-account limiter (GCRA): <see cref="AcquireAsync"/> reserves units synchronously in arrival order, then sleeps until they are due.
/// State changes happen under one lock in short synchronous sections, so the behavior matches the Swift actor (which is re-entrant at every await).
/// </summary>
public sealed class QuotaGovernor
{
    /// <summary>The share of the per-minute budget the background lane may use at most.</summary>
    public const double BackgroundShare = 0.5;

    /// <summary>Units the background lane may spend at once after a pause (about two full threads).</summary>
    public const int BackgroundBurstUnits = 240;

    /// <summary>How long a background call waits before it looks again at whether the foreground is idle.</summary>
    public const double BackgroundPoll = 0.5;

    /// <summary>The longest a call waits for its turn; after that it fails (<see cref="GmailErrorKind.QuotaTimeout"/>) instead of holding a sync cycle or a page load.</summary>
    public const double MaxWait = 60;

    /// <summary>First cooldown after Gmail's "rate limit exceeded"; doubles with each hit in a row, up to <see cref="MaxCooldown"/>.</summary>
    public const double BaseCooldown = 15;

    public const double MaxCooldown = 120;

    /// <summary>How long the prefetch stays away after a rate limit (twice that after a repeated one).</summary>
    public const double BackgroundPause = 300;

    /// <summary>Waits longer than this are written to the log.</summary>
    private const double SlowWait = 1;

    /// <summary>After the cooldown the bulk lane lets the interactive call (the thread the user is opening) go first.</summary>
    private const double BulkGrace = 2;

    /// <summary>A wait that long shows as "Waiting for Gmail...".</summary>
    private const double VisibleWait = 3;

    private readonly Lock _gate = new();
    private readonly QuotaConfig _config;
    private readonly GmailClock _clock;
    private readonly bool _unlimited;
    private readonly Action<string>? _log;
    private double _theoreticalArrival;
    private double _backgroundArrival;
    private int _foregroundWaiting;
    private int _unitsCharged;
    private double _cooldownUntil;
    private double _backgroundPausedUntil;
    private double? _lastHit;
    private int _hitsInARow;
    private int _slowWaiters;
    private Action<QuotaWait>? _observer;
    private QuotaWait _reported = QuotaWait.None;

    /// <param name="log">Receives one line per rate limit and per long wait: operation names, counts and seconds, never mailbox content.</param>
    public QuotaGovernor(QuotaConfig? config = null, GmailClock? clock = null, Action<string>? log = null)
    {
        _config = config ?? QuotaConfig.Production;
        _clock = clock ?? GmailClock.System;
        _log = log;
    }

    private QuotaGovernor(GmailClock clock, Action<string>? log)
    {
        _config = QuotaConfig.Production;
        _clock = clock;
        _unlimited = true;
        _log = log;
    }

    /// <summary>No waiting: only counts units.</summary>
    public static QuotaGovernor Unlimited(GmailClock? clock = null, Action<string>? log = null) => new(clock ?? GmailClock.System, log);

    public int UnitsCharged
    {
        get
        {
            lock (_gate)
            {
                return _unitsCharged;
            }
        }
    }

    /// <summary>The current state, as the footer shows it.</summary>
    public QuotaWait State
    {
        get
        {
            lock (_gate)
            {
                return StateLocked();
            }
        }
    }

    public double CooldownRemaining
    {
        get
        {
            lock (_gate)
            {
                return Math.Max(_cooldownUntil - _clock.Now(), 0);
            }
        }
    }

    /// <summary>How long the prefetch must keep away.</summary>
    public double BackgroundPauseRemaining
    {
        get
        {
            lock (_gate)
            {
                return Math.Max(_backgroundPausedUntil - _clock.Now(), 0);
            }
        }
    }

    /// <summary>
    /// Called with the new state whenever it changes (a cooldown starts, a long wait starts or ends). The observer runs under the governor's
    /// lock, in order: it must return quickly and never call back into the governor.
    /// </summary>
    public void SetObserver(Action<QuotaWait>? observer)
    {
        lock (_gate)
        {
            _observer = observer;
        }
    }

    /// <summary>
    /// Gmail said the rate limit was exceeded (429, or 403 with a rate reason): the whole account stops for the cooldown (at least
    /// <c>Retry-After</c>), and the prefetch for much longer. After it, the interactive lane goes first.
    /// </summary>
    public void NoteRateLimited(string operation, double? retryAfter)
    {
        double cooldown;
        int hits;
        lock (_gate)
        {
            var now = _clock.Now();
            if (_lastHit is { } last && now - last > BackgroundPause)
            {
                _hitsInARow = 0;
            }

            _hitsInARow++;
            _lastHit = now;
            var growing = Math.Min(BaseCooldown * Math.Pow(2, _hitsInARow - 1), MaxCooldown);
            cooldown = Math.Max(growing, Math.Min(retryAfter ?? 0, 300));
            _cooldownUntil = Math.Max(_cooldownUntil, now + cooldown);
            _backgroundPausedUntil = Math.Max(_backgroundPausedUntil, now + (BackgroundPause * Math.Min(_hitsInARow, 2)));
            hits = _hitsInARow;
            ReportLocked();
        }

        Log(FormattableString.Invariant($"quota: rate limited op={operation} hits={hits} cooldown={cooldown} s"));
    }

    /// <summary>
    /// Reserves <paramref name="units"/> and waits until the budget allows them. Requests bigger than the burst are paid in time.
    /// Calls made inside the <see cref="QuotaLane.Bulk"/> lane (page downloads) never reserve far ahead: they wait until the backlog is under
    /// 80% of the burst, so the small calls of a sync cycle (history, labels) always find room and are never queued behind a page's worth of downloads.
    /// </summary>
    public async Task AcquireAsync(int units, CancellationToken cancellationToken = default)
    {
        if (units <= 0)
        {
            return;
        }

        lock (_gate)
        {
            _unitsCharged += units;
        }

        if (_unlimited)
        {
            return;
        }

        var interval = 60.0 / _config.UnitsPerMinute;
        var tolerance = _config.BurstUnits * interval;
        var started = _clock.Now();
        var lane = QuotaLanes.Current;
        try
        {
            if (lane == QuotaLane.Background)
            {
                // The prefetch does not wait out a rate limit: it is turned away and tries again later (see BackgroundPauseRemaining).
                if (BackgroundPauseRemaining > 0 || CooldownRemaining > 0)
                {
                    throw Timeout(units, lane);
                }

                await AcquireBackgroundAsync(units, interval, tolerance, started, cancellationToken).ConfigureAwait(false);
                return;
            }

            lock (_gate)
            {
                _foregroundWaiting++;
            }

            try
            {
                await WaitOutCooldownAsync(lane, started, cancellationToken).ConfigureAwait(false);
                if (lane == QuotaLane.Bulk)
                {
                    var limit = tolerance * 0.8;
                    while (true)
                    {
                        double backlog;
                        lock (_gate)
                        {
                            backlog = _theoreticalArrival - _clock.Now();
                        }

                        // The margin keeps float rounding from turning the last wait into an endless loop of tiny ones.
                        if (backlog <= limit + 0.001)
                        {
                            break;
                        }

                        CheckDeadline(started, lane);
                        await SleepVisiblyAsync(backlog - limit, cancellationToken).ConfigureAwait(false);
                    }
                }

                double wait;
                lock (_gate)
                {
                    var now = _clock.Now();
                    var start = Math.Max(_theoreticalArrival, now);
                    var arrival = start + (units * interval);
                    wait = arrival - tolerance - now;

                    // Too far ahead to be worth waiting for: refuse before reserving, so the budget is not spent on a call that never goes out.
                    if (wait > MaxWait)
                    {
                        throw Timeout(units, lane);
                    }

                    _theoreticalArrival = arrival;
                }

                if (wait > 0)
                {
                    await SleepVisiblyAsync(wait, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                lock (_gate)
                {
                    _foregroundWaiting--;
                }
            }
        }
        finally
        {
            var waited = _clock.Now() - started;
            if (waited > SlowWait)
            {
                Log(FormattableString.Invariant($"quota: waited lane={lane} units={units} seconds={waited}"));
            }
        }
    }

    private QuotaWait StateLocked()
    {
        var remaining = _cooldownUntil - _clock.Now();
        if (remaining > 0)
        {
            return QuotaWait.Cooldown(remaining);
        }

        return _slowWaiters > 0 ? QuotaWait.Slow : QuotaWait.None;
    }

    private void ReportLocked()
    {
        var now = StateLocked();
        if (now == _reported)
        {
            return;
        }

        _reported = now;
        _observer?.Invoke(now);
    }

    private void Log(string line) => _log?.Invoke(line);

    /// <summary>Sleeps until the cooldown that applies to the lane is over (the call's own deadline still counts).</summary>
    private async Task WaitOutCooldownAsync(QuotaLane lane, double started, CancellationToken cancellationToken)
    {
        double until;
        lock (_gate)
        {
            until = _cooldownUntil;
        }

        // Never rate limited: nothing to wait out (and no grace period to add).
        if (until <= 0)
        {
            return;
        }

        while (true)
        {
            double cooldownUntil;
            double now;
            lock (_gate)
            {
                cooldownUntil = _cooldownUntil;
                now = _clock.Now();
            }

            var target = lane == QuotaLane.Bulk ? cooldownUntil + BulkGrace : cooldownUntil;
            var remaining = target - now;
            if (remaining <= 0)
            {
                return;
            }

            if (remaining > MaxWait || now - started > MaxWait)
            {
                throw Timeout(0, lane);
            }

            await _clock.Sleep(Math.Min(remaining, 1), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A sleep that shows as "Waiting for Gmail..." when it is long.</summary>
    private async Task SleepVisiblyAsync(double seconds, CancellationToken cancellationToken)
    {
        if (seconds <= VisibleWait)
        {
            await _clock.Sleep(seconds, cancellationToken).ConfigureAwait(false);
            return;
        }

        lock (_gate)
        {
            _slowWaiters++;
            ReportLocked();
        }

        try
        {
            await _clock.Sleep(seconds, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _slowWaiters--;
                ReportLocked();
            }
        }
    }

    private void CheckDeadline(double started, QuotaLane lane)
    {
        if (_clock.Now() - started > MaxWait)
        {
            throw Timeout(0, lane);
        }
    }

    private GmailException Timeout(int units, QuotaLane lane)
    {
        Log(FormattableString.Invariant($"quota: wait exceeded {MaxWait} s lane={lane} units={units}"));
        return GmailException.QuotaTimeout();
    }

    /// <summary>
    /// The background lane only spends what the foreground leaves unused. It waits while any interactive or bulk call is asleep in
    /// <see cref="AcquireAsync"/> or has a backlog of more than a tenth of the burst reserved, then pays at <see cref="BackgroundShare"/> of the
    /// rate, so a prefetch can never use more than that share of the minute whatever the foreground does. Its units are also booked on the shared
    /// clock, so what it spends is never spent twice.
    /// </summary>
    private async Task AcquireBackgroundAsync(int units, double interval, double tolerance, double started, CancellationToken cancellationToken)
    {
        var idleBacklog = (tolerance * 0.1) + 0.001;

        // The background lane may wait a long time for a busy foreground; its deadline is longer, and it is only the prefetch that gives up.
        while (true)
        {
            bool busy;
            lock (_gate)
            {
                busy = _foregroundWaiting > 0 || _theoreticalArrival - _clock.Now() > idleBacklog;
            }

            if (!busy)
            {
                break;
            }

            if (_clock.Now() - started > MaxWait * 5)
            {
                throw Timeout(units, QuotaLane.Background);
            }

            await _clock.Sleep(BackgroundPoll, cancellationToken).ConfigureAwait(false);
        }

        double wait;
        lock (_gate)
        {
            var now = _clock.Now();
            var ownInterval = interval / BackgroundShare;
            var ownTolerance = BackgroundBurstUnits * ownInterval;
            _backgroundArrival = Math.Max(_backgroundArrival, now) + (units * ownInterval);
            _theoreticalArrival = Math.Max(_theoreticalArrival, now) + (units * interval);
            wait = _backgroundArrival - ownTolerance - now;
        }

        if (wait > 0)
        {
            await _clock.Sleep(wait, cancellationToken).ConfigureAwait(false);
        }
    }
}
