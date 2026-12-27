using System.Threading.Channels;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>Covers the portable half of <c>SystemEvents.swift</c> (path filtering, bursts); wake events come from the shell.</summary>
public class SystemEventsTests
{
    [Fact]
    public void TheFirstPathReportIsNotAChange()
    {
        var tracker = new NetworkPathTracker();
        Assert.False(tracker.OnUpdate(true));
        Assert.True(tracker.OnUpdate(true));
    }

    [Fact]
    public void ComingBackOnlineIsAChangeAndGoingOfflineIsNot()
    {
        var tracker = new NetworkPathTracker();
        tracker.Seed(true);
        Assert.False(tracker.OnUpdate(false));
        Assert.True(tracker.OnUpdate(true));
    }

    [Fact]
    public void ASeededTrackerReportsAddressChangesWhileOnline()
    {
        var tracker = new NetworkPathTracker();
        tracker.Seed(true);
        Assert.True(tracker.OnUpdate(true));
    }

    [Fact]
    public async Task PublishedEventsReachTheReader()
    {
        using var source = new SystemEventSource();
        source.Publish(SystemEvent.Resumed);
        Assert.Equal(SystemEvent.Resumed, await source.Events.ReadAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token));
    }

    [Fact]
    public async Task DisposingCompletesTheStream()
    {
        var source = new SystemEventSource();
        source.AttachNetworkMonitoring();
        source.Dispose();
        await source.Events.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ABurstBecomesOneHandlerCallWithDistinctEvents()
    {
        var channel = Channel.CreateUnbounded<SystemEvent>();
        var calls = new List<SystemEvent[]>();
        var settled = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // The settle wait is the moment more events of the burst arrive.
        Func<TimeSpan, CancellationToken, Task> sleeper = (_, _) =>
        {
            channel.Writer.TryWrite(SystemEvent.NetworkChanged);
            channel.Writer.TryWrite(SystemEvent.Resumed);
            return Task.CompletedTask;
        };

        channel.Writer.TryWrite(SystemEvent.NetworkChanged);
        var pump = SystemEventPump.RunAsync(
            channel.Reader,
            events =>
            {
                lock (calls)
                {
                    calls.Add([.. events.OrderBy(e => e)]);
                }

                settled.TrySetResult();
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(1),
            sleeper,
            cancel.Token);
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        channel.Writer.TryComplete();
        await pump;
        lock (calls)
        {
            Assert.Equal([SystemEvent.NetworkChanged, SystemEvent.Resumed], calls[0]);
        }
    }

    [Fact]
    public async Task ThePumpStopsWhenCancelled()
    {
        var channel = Channel.CreateUnbounded<SystemEvent>();
        using var cancel = new CancellationTokenSource();
        var pump = SystemEventPump.RunAsync(channel.Reader, _ => Task.CompletedTask, TimeSpan.Zero, null, cancel.Token);
        await cancel.CancelAsync();
        await pump.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
