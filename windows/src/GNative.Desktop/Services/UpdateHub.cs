using System.Threading.Channels;
using GNative.Core.Mail;

namespace GNative.Desktop.Services;

/// <summary>
/// Fans data source updates out to every subscriber. An update names the accounts whose data moved, nothing else.
/// Updates are coalesced: the first one goes out at once, and the ones that follow within the interval leave together as a single
/// update naming the union of their accounts. A page download publishes dozens of events (progress, threads, status); each used to
/// rebuild the window's counters and list, so the UI never caught up (UpdateHub in AppServices.swift).
/// </summary>
public sealed class UpdateHub : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Channel<DataSourceUpdate>> _subscribers = [];
    private readonly HashSet<AccountId> _pending = [];
    private readonly TimeSpan _interval;
    private readonly TimeProvider _time;
    private DateTimeOffset? _lastFlush;
    private bool _scheduled;
    private ITimer? _timer;

    public UpdateHub(TimeSpan? interval = null, TimeProvider? time = null)
    {
        _interval = interval ?? TimeSpan.FromMilliseconds(80);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>A new stream of updates; it ends when <paramref name="cancellation"/> does.</summary>
    public async IAsyncEnumerable<DataSourceUpdate> StreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation = default)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateUnbounded<DataSourceUpdate>();
        lock (_gate)
        {
            _subscribers[id] = channel;
        }

        try
        {
            await foreach (var update in channel.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
            {
                yield return update;
            }
        }
        finally
        {
            lock (_gate)
            {
                _ = _subscribers.Remove(id);
            }
        }
    }

    /// <summary>Raised on the publishing thread for every delivered update (the UI marshals it itself).</summary>
    public event Action<DataSourceUpdate>? Delivered;

    public void Publish(IEnumerable<AccountId> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        HashSet<AccountId>? flush = null;
        lock (_gate)
        {
            var before = _pending.Count;
            _pending.UnionWith(accounts);
            if (_pending.Count == 0 && before == 0)
            {
                return;
            }

            if (_scheduled)
            {
                return;
            }

            var now = _time.GetUtcNow();
            if (_lastFlush is { } last && now - last < _interval)
            {
                _scheduled = true;
                _timer?.Dispose();
                _timer = _time.CreateTimer(_ => FlushScheduled(), null, _interval - (now - last), Timeout.InfiniteTimeSpan);
                return;
            }

            _lastFlush = now;
            flush = [.. _pending];
            _pending.Clear();
        }

        Deliver(flush);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            foreach (var channel in _subscribers.Values)
            {
                _ = channel.Writer.TryComplete();
            }

            _subscribers.Clear();
        }
    }

    private void FlushScheduled()
    {
        HashSet<AccountId> flush;
        lock (_gate)
        {
            _scheduled = false;
            _lastFlush = _time.GetUtcNow();
            flush = [.. _pending];
            _pending.Clear();
        }

        if (flush.Count > 0)
        {
            Deliver(flush);
        }
    }

    private void Deliver(HashSet<AccountId> accounts)
    {
        var update = new DataSourceUpdate(accounts);
        Channel<DataSourceUpdate>[] targets;
        lock (_gate)
        {
            targets = [.. _subscribers.Values];
        }

        foreach (var channel in targets)
        {
            _ = channel.Writer.TryWrite(update);
        }

        Delivered?.Invoke(update);
    }
}
