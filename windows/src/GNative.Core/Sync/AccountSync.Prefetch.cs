using GNative.Core.Gmail;
using GNative.Core.Model;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    private bool _prefetchRunning;
    private Task? _prefetchTask;
    private DateTimeOffset? _lastUserActivity;

    /// <summary>Threads the prefetch gave up on this session (gone from Gmail, or failing for good); a relaunch tries them again.</summary>
    private readonly HashSet<string> _prefetchSkipped = [];

    internal IReadOnlyCollection<string> PrefetchSkipped
    {
        get
        {
            lock (_gate)
            {
                return [.. _prefetchSkipped];
            }
        }
    }

    // MARK: Signals

    /// <summary>The user scrolled or loaded a page: the prefetch stays quiet for its quiet period.</summary>
    public void NoteUserActivity()
    {
        var now = Clock.Now();
        lock (_gate)
        {
            _lastUserActivity = now;
        }
    }

    /// <summary>Starts the prefetch if it is not running (after each cycle, and when the setting is switched on).</summary>
    public void StartPrefetch()
    {
        lock (_gate)
        {
            if (_prefetchRunning || _stopped || _stop.IsCancellationRequested || !Config.Prefetch.IsEnabled())
            {
                return;
            }

            _prefetchRunning = true;
            _prefetchTask = Task.Run(
                async () =>
                {
                    try
                    {
                        await RunPrefetchAsync(_stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Stopped.
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _prefetchRunning = false;
                        }
                    }
                },
                CancellationToken.None);
        }
    }

    /// <summary>Runs the prefetch to its end now (for tests). Normally <see cref="StartPrefetch"/> does this in the background.</summary>
    internal async Task PrefetchToCompletionAsync()
    {
        StartPrefetch();
        Task? task;
        lock (_gate)
        {
            task = _prefetchTask;
        }

        if (task is not null)
        {
            await task.ConfigureAwait(false);
        }
    }

    // MARK: Worker

    /// <summary>
    /// Downloads, in the background lane, the full threads the store has without bodies: unread Inbox first, then the rest of the Inbox,
    /// then the other mailboxes. Ends when nothing is left, the setting is off, the PC is offline or low on power, or the cache is full.
    /// </summary>
    private async Task RunPrefetchAsync(CancellationToken cancellationToken)
    {
        var policy = Config.Prefetch;
        var failures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!await PrefetchPermittedAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            // After Gmail's rate limit the prefetch stays away for minutes; the first call after the cooldown is the user's.
            var pause = Client.BackgroundPauseRemaining;
            if (pause > 0)
            {
                await SleepQuietlyAsync(TimeSpan.FromSeconds(Math.Min(pause, 30)), cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (IsForegroundActive())
            {
                await SleepQuietlyAsync(policy.PollInterval, cancellationToken).ConfigureAwait(false);
                continue;
            }

            IReadOnlyList<string> candidates;
            int skippedCount;
            lock (_gate)
            {
                skippedCount = _prefetchSkipped.Count;
            }

            candidates = await BestEffort.TryAsync(() => Store.GetThreadsMissingBodiesAsync(AccountId, policy.BatchSize + skippedCount, cancellationToken)).ConfigureAwait(false) ?? [];
            List<string> ids;
            lock (_gate)
            {
                ids = candidates.Where(id => !_prefetchSkipped.Contains(id)).Take(policy.BatchSize).ToList();
            }

            if (ids.Count == 0)
            {
                Log("prefetch finished, nothing left");
                return;
            }

            try
            {
                var started = Clock.Now();
                var stored = await FetchInBackgroundAsync(ids, cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    _prefetchSkipped.UnionWith(ids.Except(stored));
                }

                failures = 0;
                Log($"prefetch batch asked={ids.Count} stored={stored.Count} seconds={(Clock.Now() - started).TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
                if (stored.Count > 0)
                {
                    Emit(new SyncEventKind.ThreadsChanged(stored.ToValueList()));
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Log("prefetch batch failed: " + SyncFailure.LogText(error));
                if (error is not GmailException gmail)
                {
                    lock (_gate)
                    {
                        _prefetchSkipped.UnionWith(ids);
                    }

                    continue;
                }

                // Turned away by the quota (a rate limit is on): not the threads' fault, so they are not skipped.
                if (gmail.Kind == GmailErrorKind.QuotaTimeout)
                {
                    await SleepQuietlyAsync(policy.PollInterval, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                switch (gmail.Failure)
                {
                    case Failure.RateLimited:
                        failures++;
                        await SleepQuietlyAsync(Backoff(policy.Backoff, policy.MaxBackoff, failures), cancellationToken).ConfigureAwait(false);
                        break;
                    case Failure.NeverSent:
                        return;
                    default:
                        lock (_gate)
                        {
                            _prefetchSkipped.UnionWith(ids);
                        }

                        break;
                }
            }
        }
    }

    private async Task SleepQuietlyAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Clock.SleepAsync(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A clock that cancels its own sleep: the loop looks again.
        }
    }

    private async Task<bool> PrefetchPermittedAsync(CancellationToken cancellationToken)
    {
        var policy = Config.Prefetch;
        if (!policy.IsEnabled() || !policy.EnvironmentAllows())
        {
            return false;
        }

        if (Status is AccountSyncStatus.Offline or AccountSyncStatus.LoginExpired)
        {
            return false;
        }

        if (policy.CacheLimitBytes is { } limit)
        {
            var bytes = await BestEffort.TryAsync(() => Store.GetBlobBytesAsync(cancellationToken)).ConfigureAwait(false);
            if (bytes >= limit)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A cycle, a page load or an opening conversation is running, or the user just scrolled.</summary>
    private bool IsForegroundActive()
    {
        var now = Clock.Now();
        lock (_gate)
        {
            if (_cycleRunning || _foregroundBusy > 0)
            {
                return true;
            }

            return _lastUserActivity is { } last && now - last < Config.Prefetch.QuietPeriod;
        }
    }

    /// <summary>
    /// <c>threads.get</c> in full for each id, a few at a time, in the background quota lane; written to the store as they land.
    /// Returns the ids stored.
    /// </summary>
    private async Task<IReadOnlyList<string>> FetchInBackgroundAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        var stored = new List<string>();
        var senders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(
            ids,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(Config.Prefetch.Concurrency, 1), CancellationToken = cancellationToken },
            async (id, token) =>
            {
                var thread = await QuotaLanes.RunAsync(QuotaLane.Background, () => FetchThreadAsync(Client, id, MessageFormat.Full, token)).ConfigureAwait(false);
                if (thread is not null && await StoreThreadAsync(thread, full: true, token).ConfigureAwait(false) is { } messages)
                {
                    lock (stored)
                    {
                        stored.Add(thread.Id);
                        senders.UnionWith(messages.Where(message => message.From is not null).Select(message => message.From!.Email));
                    }
                }
            }).ConfigureAwait(false);
        await ReapplyPendingOperationsAsync(null, cancellationToken).ConfigureAwait(false);
        QueueSenderRefresh(senders);
        return stored;
    }
}
