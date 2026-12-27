using GNative.Core.Imap;
using GNative.Core.Model;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    private bool _prefetchRunning;
    private Task? _prefetchTask;
    private DateTimeOffset? _lastUserActivity;

    /// <summary>Threads the prefetch gave up on this session (gone from the server, or failing for good); a relaunch tries them again.</summary>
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
                switch (SyncFailure.From(error))
                {
                    case SyncFailure.RateLimited:
                        failures++;
                        await SleepQuietlyAsync(Backoff(policy.Backoff, policy.MaxBackoff, failures), cancellationToken).ConfigureAwait(false);
                        break;
                    case SyncFailure.Offline or SyncFailure.LoginExpired:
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
    /// Reads the bodies of the threads' messages that have none (<c>UID FETCH BODY.PEEK[]</c>, a few messages per command), writing each to
    /// the store as it lands. Returns the ids of the threads that now have all they could get.
    /// </summary>
    private async Task<IReadOnlyList<string>> FetchInBackgroundAsync(IReadOnlyList<string> threadIds, CancellationToken cancellationToken)
    {
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var thread in threadIds)
        {
            foreach (var message in await Store.GetMessagesAsync(AccountId, thread, cancellationToken).ConfigureAwait(false))
            {
                if (await Store.GetBodyAsync(AccountId, message.Id, BodyFormat.Full, cancellationToken).ConfigureAwait(false) is null)
                {
                    wanted[message.Id] = thread;
                }
            }
        }

        var stored = (await DownloadBodiesAsync([.. wanted.Keys], cancellationToken).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        var incomplete = wanted.Where(pair => !stored.Contains(pair.Key)).Select(pair => pair.Value).ToHashSet(StringComparer.Ordinal);
        return [.. threadIds.Where(id => !incomplete.Contains(id))];
    }
}
