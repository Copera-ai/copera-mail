using System.Net.NetworkInformation;
using System.Threading.Channels;

namespace GNative.Core.Sync;

public enum SystemEvent
{
    /// <summary>The network went from unavailable to available, or its addresses changed while available.</summary>
    NetworkChanged,

    /// <summary>The PC woke from sleep. The shell publishes this (the portable engine has no power API).</summary>
    Resumed,
}

/// <summary>Decides which network notifications count: only a satisfied path, and not the very first report.</summary>
public sealed class NetworkPathTracker
{
    private bool? _last;

    /// <summary>The state at the time monitoring starts: reported nothing, only remembered.</summary>
    public void Seed(bool available) => _last = available;

    /// <summary>A path update. Returns <c>true</c> when it should become <see cref="SystemEvent.NetworkChanged"/>.</summary>
    public bool OnUpdate(bool available)
    {
        var emit = available && _last is not null;
        _last = available;
        return emit;
    }
}

/// <summary>Network and wake notifications as one stream. Publish from the shell, or attach the portable network monitor.</summary>
public sealed class SystemEventSource : IDisposable
{
    private readonly Channel<SystemEvent> _events = Channel.CreateBounded<SystemEvent>(
        new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly NetworkPathTracker _tracker = new();
    private readonly object _gate = new();
    private bool _attached;
    private bool _disposed;

    public ChannelReader<SystemEvent> Events => _events.Reader;

    public void Publish(SystemEvent systemEvent) => _events.Writer.TryWrite(systemEvent);

    /// <summary>Starts watching the network through <see cref="NetworkChange"/> (portable, no Windows-only API).</summary>
    public void AttachNetworkMonitoring()
    {
        lock (_gate)
        {
            if (_attached || _disposed)
            {
                return;
            }

            _attached = true;
            _tracker.Seed(NetworkInterface.GetIsNetworkAvailable());
        }

        NetworkChange.NetworkAvailabilityChanged += OnAvailabilityChanged;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
    }

    private void OnAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Update(e.IsAvailable);

    private void OnAddressChanged(object? sender, EventArgs e) => Update(NetworkInterface.GetIsNetworkAvailable());

    private void Update(bool available)
    {
        bool emit;
        lock (_gate)
        {
            emit = _tracker.OnUpdate(available);
        }

        if (emit)
        {
            Publish(SystemEvent.NetworkChanged);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        NetworkChange.NetworkAvailabilityChanged -= OnAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        _events.Writer.TryComplete();
    }
}

/// <summary>Turns bursts of system events into one call (address changes arrive in clusters).</summary>
public static class SystemEventPump
{
    /// <summary>Runs until <paramref name="cancellationToken"/> is cancelled or the stream completes.</summary>
    /// <param name="events">The stream to read.</param>
    /// <param name="handler">Called once per burst with the distinct events in it (reconnect the servers, run a sync).</param>
    /// <param name="settle">How long to wait for the burst to end before calling the handler.</param>
    /// <param name="sleeper">Replaceable wait; <c>null</c> uses real time.</param>
    /// <param name="cancellationToken">Stops the pump.</param>
    public static async Task RunAsync(
        ChannelReader<SystemEvent> events,
        Func<IReadOnlyCollection<SystemEvent>, Task> handler,
        TimeSpan settle,
        Func<TimeSpan, CancellationToken, Task>? sleeper,
        CancellationToken cancellationToken)
    {
        var wait = sleeper ?? ((delay, token) => Task.Delay(delay, token));
        try
        {
            while (await events.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var burst = new HashSet<SystemEvent>();
                while (events.TryRead(out var first))
                {
                    burst.Add(first);
                }

                await wait(settle, cancellationToken).ConfigureAwait(false);
                while (events.TryRead(out var more))
                {
                    burst.Add(more);
                }

                if (burst.Count > 0)
                {
                    await handler(burst.ToArray()).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the caller.
        }
    }
}
