using GNative.Core.Gmail;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports <c>BackgroundLaneTests.swift</c> (SW-74): the background lane spends only what the foreground leaves, and never more than half the per-minute budget.</summary>
public class BackgroundLaneTests
{
    private static Task Background(QuotaGovernor governor, int units) =>
        QuotaLanes.RunAsync(QuotaLane.Background, () => governor.AcquireAsync(units));

    [Fact]
    public async Task ALongPrefetchStaysUnderHalfTheMinuteBudget()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);

        // 300 full threads (120 units each) in the background lane, with nothing else going on.
        for (var i = 0; i < 300; i++)
        {
            await Background(governor, GmailCost.ThreadsGetFor(MessageFormat.Full));
        }

        var units = governor.UnitsCharged;
        Assert.Equal(36_000, units);

        // Past its small burst it pays 2,700 units a minute (half of 5,400): 36,000 - 240 units take about 795 s.
        var perMinute = (double)(units - QuotaGovernor.BackgroundBurstUnits) / fake.Time * 60;
        Assert.True(perMinute <= 2_700 * 1.001);
        Assert.True(perMinute >= 2_700 * 0.98);
        Assert.True(fake.Time >= 790);
    }

    [Fact]
    public async Task TheFirstCallsPassWithinTheSmallBurst()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        await Background(governor, 120);
        await Background(governor, 120);
        Assert.Empty(fake.Sleeps);
        await Background(governor, 120);
        Assert.True(fake.Time > 0);
    }

    [Fact]
    public async Task ItWaitsUntilTheForegroundBacklogIsGone()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);

        // An interactive call past the burst leaves a backlog of one full burst (1,500 units, 16.7 s) behind it.
        await governor.AcquireAsync(2_300);
        var afterForeground = fake.Time;
        await Background(governor, 120);

        // The background call waits until under a tenth of the burst (150 units, 1.67 s) remains: about 15 s more.
        Assert.True(fake.Time - afterForeground >= 14.9);
        Assert.Equal(2_420, governor.UnitsCharged);
    }

    [Fact]
    public async Task ItNeverGoesAheadOfAForegroundCallThatIsWaiting()
    {
        var gate = new GatedClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, gate.Clock);
        var order = new OrderLog();
        var foreground = Task.Run(async () =>
        {
            await governor.AcquireAsync(3_000);
            order.Add("foreground");
        });
        await gate.WaitForSleepers(1);
        var prefetch = Task.Run(async () =>
        {
            await QuotaLanes.RunAsync(QuotaLane.Background, () => governor.AcquireAsync(120));
            order.Add("background");
        });
        await gate.WaitForSleepers(2);

        // The prefetch is asleep behind the waiting foreground call: it has not taken any quota.
        Assert.Empty(order.Snapshot());
        while (order.Count < 2)
        {
            gate.ReleaseAll();
            await Task.Delay(5);
        }

        await Task.WhenAll(foreground, prefetch);
        Assert.Equal(["foreground", "background"], order.Snapshot());
        Assert.Equal(3_120, governor.UnitsCharged);
    }

    [Fact]
    public async Task ABulkCallThatIsWaitingHoldsTheBackgroundLaneBack()
    {
        var gate = new GatedClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, gate.Clock);
        await governor.AcquireAsync(1_500);
        var order = new OrderLog();
        var bulk = Task.Run(async () =>
        {
            await QuotaLanes.RunAsync(QuotaLane.Bulk, () => governor.AcquireAsync(1_200));
            order.Add("bulk");
        });
        await gate.WaitForSleepers(1);
        var prefetch = Task.Run(async () =>
        {
            await QuotaLanes.RunAsync(QuotaLane.Background, () => governor.AcquireAsync(120));
            order.Add("background");
        });
        await gate.WaitForSleepers(2);
        Assert.Empty(order.Snapshot());
        while (order.Count < 2)
        {
            gate.ReleaseAll();
            await Task.Delay(5);
        }

        await Task.WhenAll(bulk, prefetch);
        Assert.Equal(["bulk", "background"], order.Snapshot());
    }

    private sealed class OrderLog
    {
        private readonly List<string> _items = [];

        public int Count
        {
            get
            {
                lock (_items)
                {
                    return _items.Count;
                }
            }
        }

        public void Add(string item)
        {
            lock (_items)
            {
                _items.Add(item);
            }
        }

        public List<string> Snapshot()
        {
            lock (_items)
            {
                return [.. _items];
            }
        }
    }
}

/// <summary>A clock whose <c>Sleep</c> waits until the test releases it; releasing moves the time forward by the sleep's length.</summary>
internal sealed class GatedClock
{
    private readonly object _gate = new();
    private double _time;
    private List<(double Seconds, TaskCompletionSource Source)> _sleepers = [];

    public GatedClock()
    {
        Clock = new GmailClock(
            () =>
            {
                lock (_gate)
                {
                    return _time;
                }
            },
            (seconds, token) =>
            {
                var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                token.Register(() => source.TrySetCanceled(token));
                lock (_gate)
                {
                    _sleepers.Add((seconds, source));
                }

                return source.Task;
            });
    }

    public GmailClock Clock { get; }

    public async Task WaitForSleepers(int count)
    {
        while (true)
        {
            lock (_gate)
            {
                if (_sleepers.Count >= count)
                {
                    return;
                }
            }

            await Task.Delay(2);
        }
    }

    public void ReleaseAll()
    {
        List<(double Seconds, TaskCompletionSource Source)> released;
        lock (_gate)
        {
            released = _sleepers;
            _sleepers = [];
        }

        foreach (var (seconds, source) in released)
        {
            lock (_gate)
            {
                _time += seconds;
            }

            source.TrySetResult();
        }
    }
}
