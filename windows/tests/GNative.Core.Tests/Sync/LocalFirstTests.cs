using GNative.Core.Imap;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;
using static GNative.Core.Tests.Sync.FakeGmailServer;

namespace GNative.Core.Tests.Sync;

/// <summary>SW-106: opening a conversation never waits behind background work; arrivals carry their full body.</summary>
public sealed class PriorityGateTests
{
    [Fact]
    public async Task AForegroundWaiterIsServedBeforeQueuedBackgroundOnes()
    {
        var gate = new PriorityGate();
        await gate.WaitAsync(foreground: false, CancellationToken.None);
        var order = new List<string>();
        // Each call runs synchronously up to its queueing, so the arrival order is exactly this one.
        var tasks = new List<Task> { Enter("background-1"), Enter("background-2"), Enter("foreground-1"), Enter("foreground-2") };

        // The holder is never interrupted; at its release the next is a foreground one, each lane in arrival order.
        gate.Release();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(["foreground-1", "foreground-2", "background-1", "background-2"], order);

        async Task Enter(string name)
        {
            await gate.WaitAsync(name.StartsWith("foreground", StringComparison.Ordinal), CancellationToken.None);
            lock (order)
            {
                order.Add(name);
            }

            gate.Release();
        }
    }

    [Fact]
    public async Task ACancelledWaiterLeavesTheQueueAndTheGateStaysUsable()
    {
        var gate = new PriorityGate();
        await gate.WaitAsync(foreground: false, CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        var waiting = gate.WaitAsync(foreground: true, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<TaskCanceledException>(() => waiting);
        Assert.Equal(0, gate.ForegroundWaiting);

        gate.Release();
        await gate.WaitAsync(foreground: false, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        gate.Release();
    }

    [Fact]
    public async Task TheForegroundMarkFollowsTheFlowAndEndsWithTheScope()
    {
        Assert.False(ImapPriority.IsForeground);
        using (ImapPriority.Foreground())
        {
            Assert.True(ImapPriority.IsForeground);
            await Task.Yield();
            Assert.True(ImapPriority.IsForeground);
            Assert.True(await Task.Run(() => ImapPriority.IsForeground));
        }

        Assert.False(ImapPriority.IsForeground);
    }
}

public sealed class LocalFirstSyncTests
{
    [Fact]
    public async Task EachBackfillGateHoldFetchesAtMostOneWindow()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { BackfillEnabled = true, FirstPaintCount = 5, BackfillBatch = 20, BackfillWindows = 3 });
        _ = env.Seed(5);
        for (var index = 0; index < 90; index++)
        {
            _ = env.Gmail.Add($"Old {index}", inbox: false, ageSeconds: 100_000 + index);
        }

        _ = await env.Sync.SyncNowAsync();
        await env.Sync.BackfillToCompletionAsync();

        var windows = env.Gmail.HeaderRangeCounts;
        Assert.NotEmpty(windows);
        Assert.All(windows, count => Assert.Equal(1, count));
        Assert.True(windows.Count >= 5);
    }

    [Fact]
    public async Task OpeningAThreadDownloadsTheNewestMissingMessageAlone()
    {
        await using var env = await SyncEnv.CreateAsync();
        var first = env.Gmail.Add("Plan", ageSeconds: 300);
        var middle = env.Gmail.Add("Re: Plan", thread: first, ageSeconds: 200);
        var newest = env.Gmail.Add("Re: Re: Plan", thread: first, ageSeconds: 100);
        _ = await env.Sync.SyncNowAsync();

        await env.Sync.LoadFullThreadAsync(Hex(first));

        var fetches = env.Gmail.BodyFetches;
        Assert.Equal(2, fetches.Count);
        Assert.Single(fetches[0]);
        Assert.Equal(2, fetches[1].Length);
        // The single first fetch is the newest message: its body is what the stored copy of that id holds.
        Assert.Equal(env.Gmail.RawOf(newest), await env.Store.GetBodyAsync(env.Id, Hex(newest), BodyFormat.Full));
        Assert.Equal(env.Gmail.RawOf(middle), await env.Store.GetBodyAsync(env.Id, Hex(middle), BodyFormat.Full));
        Assert.Equal(env.Gmail.RawOf(first), await env.Store.GetBodyAsync(env.Id, Hex(first), BodyFormat.Full));
        Assert.Contains(Hex(first), await env.Log.ChangedThreadsAsync());
    }

    [Fact]
    public async Task OpeningAThreadNeverSearchesTheBinsForMessagesInAllMail()
    {
        await using var env = await SyncEnv.CreateAsync();
        var first = env.Gmail.Add("Plan", ageSeconds: 300);
        _ = env.Gmail.Add("Re: Plan", thread: first, ageSeconds: 100);
        _ = await env.Sync.SyncNowAsync();

        await env.Sync.LoadFullThreadAsync(Hex(first));

        Assert.Equal(0, env.Gmail.CallCount("SEARCH-MSGID"));
    }

    [Fact]
    public async Task NewMailLargerThanThePrefixGetsItsFullBodyAfterTheArrival()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = env.Seed(2);
        _ = await env.Sync.SyncNowAsync();

        var big = env.Gmail.Add("Big newsletter", body: new string('x', 40_000));
        _ = await env.Sync.SyncNowAsync();

        var stored = await env.Store.GetBodyAsync(env.Id, Hex(big), BodyFormat.Full);
        Assert.NotNull(stored);
        Assert.Equal(env.Gmail.RawOf(big), stored);
        Assert.Contains(Hex(big), await env.Log.ChangedThreadsAsync());
        Assert.Single(await env.Log.NewMessagesAsync());
    }

    [Fact]
    public async Task OnlyTheFirstNewMailFullLimitArrivalsAreDownloaded()
    {
        var prefetch = new PrefetchPolicy { NewMailFullLimit = 2 };
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { Prefetch = prefetch });
        _ = env.Seed(1);
        _ = await env.Sync.SyncNowAsync();

        var ids = new[]
        {
            env.Gmail.Add("One", body: new string('a', 30_000), ageSeconds: 1),
            env.Gmail.Add("Two", body: new string('b', 30_000), ageSeconds: 2),
            env.Gmail.Add("Three", body: new string('c', 30_000), ageSeconds: 3),
        };
        _ = await env.Sync.SyncNowAsync();

        var withBody = 0;
        foreach (var id in ids)
        {
            withBody += await env.Store.GetBodyAsync(env.Id, Hex(id), BodyFormat.Full) is not null ? 1 : 0;
        }

        Assert.Equal(2, withBody);
    }

    [Fact]
    public async Task ANewMessageOverTheSizeCapIsLeftToTheClick()
    {
        var prefetch = new PrefetchPolicy { NewMailFullMaxBytes = 60_000 };
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { Prefetch = prefetch });
        _ = env.Seed(1);
        _ = await env.Sync.SyncNowAsync();

        var huge = env.Gmail.Add("Huge", body: new string('h', 120_000), ageSeconds: 1);
        var fits = env.Gmail.Add("Fits", body: new string('f', 30_000), ageSeconds: 2);
        _ = await env.Sync.SyncNowAsync();

        Assert.Null(await env.Store.GetBodyAsync(env.Id, Hex(huge), BodyFormat.Full));
        Assert.NotNull(await env.Store.GetBodyAsync(env.Id, Hex(fits), BodyFormat.Full));
        // The click path still gets it.
        await env.Sync.LoadFullThreadAsync(Hex(huge));
        Assert.NotNull(await env.Store.GetBodyAsync(env.Id, Hex(huge), BodyFormat.Full));
    }
}
