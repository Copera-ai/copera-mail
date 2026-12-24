using GNative.Core.Gmail;
using static GNative.Core.Tests.Gmail.TestHelpers;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports the <c>Quota governor</c> suite of <c>QuotaRetryTests.swift</c>.</summary>
public class QuotaTests
{
    [Fact]
    public async Task BurstPassesImmediatelyThenPaysInTime()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        await governor.AcquireAsync(1_500);
        Assert.Empty(fake.Sleeps);
        await governor.AcquireAsync(540);

        // 540 units at 5,400/min = 6 seconds.
        Assert.Equal(6, fake.Sleeps[0], 3);
        Assert.Equal(2_040, governor.UnitsCharged);
    }

    [Fact]
    public async Task AFirstPageOfTwentyFiveMetadataThreadsPassesWithoutWaiting()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        await governor.AcquireAsync(GmailCost.ThreadsList);
        for (var i = 0; i < 25; i++)
        {
            await governor.AcquireAsync(GmailCost.ThreadsGetFor(MessageFormat.Metadata));
        }

        Assert.Empty(fake.Sleeps);
        Assert.Equal(1_010, governor.UnitsCharged);
    }

    [Fact]
    public async Task AFullPageOfFiftyMetadataThreadsCostsTwoThousandUnitsAndWaitsOnlyForWhatPassesTheBurst()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        await governor.AcquireAsync(GmailCost.ThreadsList);
        for (var i = 0; i < 50; i++)
        {
            await QuotaLanes.RunAsync(QuotaLane.Bulk, () => governor.AcquireAsync(GmailCost.ThreadsGetFor(MessageFormat.Metadata)));
        }

        Assert.Equal(2_010, governor.UnitsCharged);

        // Bulk work keeps 20% of the burst free for the cycle's small calls, so it waits for a bit more than (2,010 - 1,500) units at 90 a second.
        Assert.True(fake.Time <= 10);
        Assert.True(fake.Sleeps.Max() < 1);
    }

    [Fact]
    public void FullFormatCostsThreeTimesTheMetadataFormat()
    {
        Assert.Equal(120, GmailCost.ThreadsGetFor(MessageFormat.Full));
        Assert.Equal(40, GmailCost.ThreadsGetFor(MessageFormat.Metadata));
        Assert.Equal(60, GmailCost.MessagesGetFor(MessageFormat.Raw));
        Assert.Equal(20, GmailCost.MessagesGetFor(MessageFormat.Minimal));
        Assert.Equal(60, GmailCost.DraftsGetFor(MessageFormat.Full));
        Assert.Equal(20, GmailCost.DraftsGetFor(MessageFormat.Metadata));
    }

    [Fact]
    public async Task ASaturatedBulkLaneNeverQueuesTheSmallCallsOfACycle()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);

        // 600 thread downloads (24,000 units, far beyond the burst) as bulk work.
        for (var i = 0; i < 600; i++)
        {
            await QuotaLanes.RunAsync(QuotaLane.Bulk, () => governor.AcquireAsync(GmailCost.ThreadsGet));
        }

        var before = fake.Sleeps.Count;
        await governor.AcquireAsync(GmailCost.HistoryList);
        await governor.AcquireAsync(GmailCost.LabelsList);
        Assert.Equal(before, fake.Sleeps.Count);
        Assert.True(fake.Time > 0);
    }

    [Fact]
    public async Task NeverExceedsRatePlusBurstInAWindow()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        var passed = 0;
        while (fake.Time < 60)
        {
            await governor.AcquireAsync(20);
            if (fake.Time < 60)
            {
                passed += 20;
            }
        }

        Assert.True(passed <= QuotaConfig.Production.MaxUnitsPerWindow);
        Assert.True(passed > QuotaConfig.Production.UnitsPerMinute);

        // 90% of Google's per-user minute, with a burst of at most 1,500 (Google averages over the minute).
        Assert.True(QuotaConfig.Production.UnitsPerMinute * 10 <= QuotaConfig.UserLimitPerMinute * 9);
        Assert.True(QuotaConfig.Production.BurstUnits <= 1_500);
    }

    [Fact]
    public async Task IdleTimeRefillsTheBurst()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(new QuotaConfig(600, 100), fake.Clock);
        await governor.AcquireAsync(100);
        fake.Advance(60);
        await governor.AcquireAsync(100);
        Assert.Empty(fake.Sleeps);
    }

    [Fact]
    public async Task RequestsBiggerThanTheBurstAreStillServed()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(new QuotaConfig(600, 100), fake.Clock);
        await governor.AcquireAsync(700);

        // (700 - 100) units at 10/s.
        Assert.Equal(60, fake.Sleeps[0], 3);
    }

    [Fact]
    public async Task ClientChargesTheCostTable()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        var server = new StubHandler(_ => StubResponse.Json("{\"id\":\"m\"}"));
        var client = new GmailClient(new FakeTokens(), new HttpClient(server), governor: governor, retry: RetryPolicy.None, clock: fake.Clock);
        await client.GetMessageAsync("m");
        await client.GetThreadAsync("t");
        await client.TrashMessageAsync("m");
        Assert.Equal(
            GmailCost.MessagesGetFor(MessageFormat.Full) + GmailCost.ThreadsGetFor(MessageFormat.Full) + GmailCost.MessagesTrash,
            governor.UnitsCharged);
    }

    [Fact]
    public async Task ACancelledWaitStopsWithoutSpendingThePace()
    {
        var gate = new GatedClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, gate.Clock);
        using var cancellation = new CancellationTokenSource();
        var waiting = Task.Run(() => governor.AcquireAsync(3_000, cancellation.Token));
        await gate.WaitForSleepers(1);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }
}
