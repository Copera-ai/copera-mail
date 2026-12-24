using System.Threading.Channels;
using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    // MARK: Cycle

    /// <summary>
    /// One full round: upload queued actions, pull from Gmail, send what is due, wake snoozes, refresh contacts and the watch.
    /// A call that arrives during a cycle makes it run again once. Returns whether the round finished without a failure.
    /// </summary>
    public Task<bool> SyncNowAsync(CancellationToken cancellationToken = default) => SyncNowAsync(quiet: false, cancellationToken);

    /// <param name="quiet">A poll-timer cycle. It shows "Syncing" and publishes nothing unless it finds work (new history, a download, queued actions).</param>
    /// <param name="cancellationToken">Stops waiting for the cycle (and cancels it).</param>
    internal async Task<bool> SyncNowAsync(bool quiet, CancellationToken cancellationToken)
    {
        int generation;
        lock (_gate)
        {
            if (_cycleRunning)
            {
                _rerunRequested = true;
                return false;
            }

            _cycleRunning = true;
            generation = ++_cycleGeneration;
        }

        _heartbeat.Beat();
        var started = Clock.Now();
        Log($"cycle start quiet={quiet}");
        var succeeded = false;
        try
        {
            succeeded = await SyncDeadline.RunAsync(
                Clock,
                Config.CycleStallDeadline,
                _heartbeat,
                token => RunCyclesAsync(quiet, generation, token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SyncException { Kind: SyncErrorKind.TimedOut })
        {
            // A stalled cycle is abandoned (it may be waiting on something that never answers) and must not write anything afterwards.
            AbandonCycle();
            Log("cycle stalled, abandoned after " + Config.CycleStallDeadline.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " s without activity");
            Fail(error);
        }
        catch (OperationCanceledException)
        {
            AbandonCycle();
        }

        lock (_gate)
        {
            _cycleRunning = false;
        }

        Log($"cycle end ok={succeeded} seconds={(Clock.Now() - started).TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
        return succeeded;
    }

    private void AbandonCycle()
    {
        lock (_gate)
        {
            _cycleGeneration++;
            _quietCycle = false;
        }
    }

    private bool IsCurrent(int generation)
    {
        lock (_gate)
        {
            return generation == _cycleGeneration;
        }
    }

    private async Task<bool> RunCyclesAsync(bool quiet, int generation, CancellationToken cancellationToken)
    {
        var succeeded = true;
        var silent = quiet;
        bool again;
        do
        {
            lock (_gate)
            {
                _rerunRequested = false;
            }

            succeeded = await CycleAsync(silent, generation, cancellationToken).ConfigureAwait(false);
            silent = false;
            lock (_gate)
            {
                again = _rerunRequested && !cancellationToken.IsCancellationRequested && generation == _cycleGeneration;
            }
        }
        while (again);
        return succeeded;
    }

    /// <summary>A quiet cycle that found work turns into a normal one: from here the UI sees it.</summary>
    internal void RevealCycle()
    {
        lock (_gate)
        {
            if (!_quietCycle)
            {
                return;
            }

            _quietCycle = false;
        }

        SetStatus(new AccountSyncStatus.Syncing());
    }

    private async Task<bool> CycleAsync(bool quiet, int generation, CancellationToken cancellationToken)
    {
        var silent = false;
        if (quiet && Status is AccountSyncStatus.Idle)
        {
            var waiting = (await BestEffort.TryAsync(() => Store.GetPendingOperationsAsync(AccountId, cancellationToken)).ConfigureAwait(false))?.Count ?? 1;
            silent = waiting == 0;
        }

        lock (_gate)
        {
            _quietCycle = silent;
        }

        try
        {
            if (!silent)
            {
                SetStatus(new AccountSyncStatus.Syncing());
            }

            await FlushOperationsAsync(force: false, cancellationToken).ConfigureAwait(false);
            _heartbeat.Beat();
            Exception? failure = null;
            try
            {
                await SyncMailAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failure = error;
            }

            _heartbeat.Beat();
            if (failure is not null)
            {
                lock (_gate)
                {
                    _quietCycle = false;
                }
            }

            // Queued sends and snoozes run even when the pull failed: offline, a send reports that it is waiting.
            await ProcessDueSendsAsync(cancellationToken).ConfigureAwait(false);
            await WakeDueSnoozesAsync(cancellationToken).ConfigureAwait(false);
            _heartbeat.Beat();
            if (!IsCurrent(generation))
            {
                return false;
            }

            if (failure is not null)
            {
                Log("cycle failed: " + SyncFailure.LogText(failure));
                Fail(failure);
                return false;
            }

            await RefreshSecondaryAsync(cancellationToken).ConfigureAwait(false);
            if (!IsCurrent(generation))
            {
                return false;
            }

            var finished = Clock.Now();
            PublishFinished(finished);
            await PruneJournalIfDueAsync(finished, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            lock (_gate)
            {
                _quietCycle = false;
            }
        }
    }

    private void PublishFinished(DateTimeOffset finished)
    {
        var republish = true;
        lock (_gate)
        {
            _lastSync = finished;
            if (_quietCycle)
            {
                _quietCycle = false;

                // Nothing happened: the status stays "synced". It is republished only when its "synced N ago" would otherwise go stale.
                if (_status is AccountSyncStatus.Idle { LastSync: { } previous } && finished - previous < Config.QuietStatusInterval)
                {
                    _status = new AccountSyncStatus.Idle(finished);
                    republish = false;
                }
            }
        }

        if (republish)
        {
            SetStatus(new AccountSyncStatus.Idle(finished));
        }
    }

    /// <summary>Applied, reverted and cancelled journal entries older than <c>JournalRetention</c> go: they only served Undo.</summary>
    private async Task PruneJournalIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_lastJournalPrune is { } last && now - last < Config.JournalPruneInterval)
            {
                return;
            }

            _lastJournalPrune = now;
        }

        await BestEffort.TryAsync(() => Store.PruneJournalAsync(now - Config.JournalRetention, cancellationToken)).ConfigureAwait(false);
    }

    internal void Fail(Exception error)
    {
        switch (SyncFailure.From(error))
        {
            case SyncFailure.Offline:
                SetStatus(new AccountSyncStatus.Offline(LastSync));
                break;
            case SyncFailure.LoginExpired:
                SetStatus(new AccountSyncStatus.LoginExpired());
                break;
            case var failure:
                SetStatus(new AccountSyncStatus.Failed(failure.Message, failure.IsTransient));
                break;
        }
    }

    /// <summary>Contacts, drafts and the push watch: slower rhythms that never fail the mail cycle.</summary>
    private async Task RefreshSecondaryAsync(CancellationToken cancellationToken)
    {
        var now = Clock.Now();
        bool contactsDue;
        bool draftsDue;
        lock (_gate)
        {
            contactsDue = _lastContactsSync is not { } contacts || now - contacts >= Config.ContactsInterval;
            draftsDue = _lastDraftsSync is not { } drafts || now - drafts >= Config.DraftsInterval;
            if (contactsDue)
            {
                _lastContactsSync = now;
            }

            if (draftsDue)
            {
                _lastDraftsSync = now;
            }
        }

        if (contactsDue)
        {
            await SyncContactsAsync(cancellationToken).ConfigureAwait(false);
        }

        if (draftsDue)
        {
            await BestEffort.TryAsync(() => PullDraftsAsync(cancellationToken)).ConfigureAwait(false);
        }

        await BestEffort.TryAsync(() => PushDraftsAsync(cancellationToken)).ConfigureAwait(false);
        await RenewWatchIfNeededAsync(cancellationToken).ConfigureAwait(false);
    }
}
