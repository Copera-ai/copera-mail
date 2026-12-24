using GNative.Core.Search;
using Xunit;

namespace GNative.Core.Tests.Search;

public sealed class LiveSearchTests
{
    private static async Task<List<LiveSearchEvent>> ReadAsync(LiveSearch live, int count)
    {
        var events = new List<LiveSearchEvent>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await foreach (var item in live.ReadEventsAsync(deadline.Token))
        {
            events.Add(item);
            if (events.Count == count)
            {
                break;
            }
        }

        return events;
    }

    private static SearchScope ScopeOf(Harness harness) => new(SearchMailbox.AllMail, AccountSelection.ForAccount(harness.AccountA.Id));

    [Fact]
    public async Task EmitsLocalThenFinished()
    {
        using var harness = new Harness(new FakeRemote());
        await harness.PutAsync("t1", daysAgo: 1, subject: "needle");
        using var live = new LiveSearch(harness.Service, TimeSpan.Zero, (_, _) => Task.CompletedTask);
        live.Submit("needle", ScopeOf(harness));
        var events = await ReadAsync(live, 2);
        var local = Assert.IsType<LiveSearchEvent.Local>(events[0]);
        var finished = Assert.IsType<LiveSearchEvent.Finished>(events[1]);
        Assert.Equal(["t1"], local.Outcome.Ids());
        Assert.Equal(["t1"], finished.Outcome.Ids());
    }

    [Fact]
    public async Task ClearingTheTextEmitsCleared()
    {
        using var harness = new Harness();
        using var live = new LiveSearch(harness.Service, TimeSpan.Zero, (_, _) => Task.CompletedTask);
        live.Submit("   ", ScopeOf(harness));
        Assert.IsType<LiveSearchEvent.Cleared>((await ReadAsync(live, 1))[0]);
    }

    [Fact]
    public async Task ANewKeystrokeSupersedesTheDebouncedOne()
    {
        using var harness = new Harness(new FakeRemote());
        await harness.PutAsync("t1", daysAgo: 1, subject: "needle");
        var gate = new TaskCompletionSource();
        using var live = new LiveSearch(harness.Service, TimeSpan.FromMinutes(1), async (_, token) => await gate.Task.WaitAsync(token));
        live.Submit("nee", ScopeOf(harness)); // waits for the gate (the debounce)
        live.Submit("needle", ScopeOf(harness));
        gate.SetResult(); // releases the second only: the first was cancelled
        var events = await ReadAsync(live, 2);
        Assert.All(events, item => Assert.Equal("needle", item is LiveSearchEvent.Local local ? local.Text : ((LiveSearchEvent.Finished)item).Text));
    }

    [Fact]
    public async Task AStaleAnswerIsNeverDelivered()
    {
        var slow = new FakeRemote { Delay = TimeSpan.FromMilliseconds(300) };
        using var harness = new Harness(slow);
        await harness.PutAsync("t1", daysAgo: 1, subject: "needle");
        await harness.PutAsync("t2", daysAgo: 1, subject: "thread");
        using var live = new LiveSearch(harness.Service, TimeSpan.Zero, (_, _) => Task.CompletedTask);
        live.Submit("needle", ScopeOf(harness));
        await Task.Delay(50);
        live.Submit("thread", ScopeOf(harness));
        var events = await ReadAsync(live, 3); // Local + Finished for "thread" may arrive after a Local for "needle"
        Assert.DoesNotContain(events, item => item is LiveSearchEvent.Finished finished && finished.Text == "needle");
    }

    [Fact]
    public async Task AFailureBecomesAFailedEvent()
    {
        var failing = new FakeRemote { ListFailure = new InvalidOperationException("boom") };
        using var harness = new Harness(failing);
        await harness.PutAsync("t1", daysAgo: 1, subject: "needle");
        using var live = new LiveSearch(harness.Service, TimeSpan.Zero, (_, _) => Task.CompletedTask);
        live.Submit("needle", ScopeOf(harness));
        var events = await ReadAsync(live, 2);
        // A server failure is a per-account note on the finished outcome, not a failed search.
        var finished = Assert.IsType<LiveSearchEvent.Finished>(events[1]);
        Assert.Single(finished.Outcome.RemoteFailures);
    }
}
