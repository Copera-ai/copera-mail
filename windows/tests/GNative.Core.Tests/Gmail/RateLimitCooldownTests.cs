using GNative.Core.Gmail;
using static GNative.Core.Tests.Gmail.TestHelpers;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports <c>RateLimitCooldownTests.swift</c>: a rate limit puts the whole account on a cooldown, keeps the prefetch away for minutes, and lets the interactive call go first.</summary>
public class RateLimitCooldownTests
{
    [Fact]
    public void ARateLimitStartsACooldownThatHonoursRetryAfterAndGrowsWhenRepeated()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        governor.NoteRateLimited("users.threads.get", null);
        Assert.Equal(QuotaGovernor.BaseCooldown, governor.CooldownRemaining);
        governor.NoteRateLimited("users.threads.get", 80);
        Assert.Equal(80, governor.CooldownRemaining);

        // A third hit in a row doubles the base again (15, 30, 60).
        var other = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        for (var i = 0; i < 3; i++)
        {
            other.NoteRateLimited("x", null);
        }

        Assert.Equal(60, other.CooldownRemaining);
    }

    [Fact]
    public async Task EveryCallWaitsOutTheCooldownAndTheInteractiveOneGoesFirst()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        governor.NoteRateLimited("users.threads.get", null);
        await QuotaLanes.RunAsync(QuotaLane.Interactive, () => governor.AcquireAsync(20));
        Assert.True(fake.Time >= QuotaGovernor.BaseCooldown && fake.Time < QuotaGovernor.BaseCooldown + 1.5);
        var afterInteractive = fake.Time;

        // The bulk lane stays a moment behind the cooldown's end, so the interactive call always passes first.
        var bulkFake = new FakeClock();
        var bulkGovernor = new QuotaGovernor(QuotaConfig.Production, bulkFake.Clock);
        bulkGovernor.NoteRateLimited("x", null);
        await QuotaLanes.RunAsync(QuotaLane.Bulk, () => bulkGovernor.AcquireAsync(20));
        Assert.True(bulkFake.Time >= QuotaGovernor.BaseCooldown + 2);
        Assert.True(bulkFake.Time > afterInteractive);
    }

    [Fact]
    public async Task TheBackgroundLaneIsTurnedAwayForMinutes()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        governor.NoteRateLimited("users.threads.get", null);
        Assert.Equal(QuotaGovernor.BackgroundPause, governor.BackgroundPauseRemaining);
        var first = await Fails(() => QuotaLanes.RunAsync(QuotaLane.Background, () => governor.AcquireAsync(120)));
        Assert.Equal(GmailErrorKind.QuotaTimeout, first.Kind);

        // Past the cooldown but inside the pause it is still turned away; after the pause it goes through.
        fake.Advance(QuotaGovernor.BaseCooldown + 5);
        var second = await Fails(() => QuotaLanes.RunAsync(QuotaLane.Background, () => governor.AcquireAsync(120)));
        Assert.Equal(GmailErrorKind.QuotaTimeout, second.Kind);
        fake.Advance(QuotaGovernor.BackgroundPause);
        await QuotaLanes.RunAsync(QuotaLane.Background, () => governor.AcquireAsync(120));
        Assert.Equal(0, governor.BackgroundPauseRemaining);
    }

    [Fact]
    public async Task TheObserverHearsTheCooldownAndALongWait()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        List<QuotaWait> seen = [];
        governor.SetObserver(state => seen.Add(state));
        governor.NoteRateLimited("users.messages.list", null);
        Assert.Equal([QuotaWait.Cooldown(QuotaGovernor.BaseCooldown)], seen);

        // A call that has to sleep more than a few seconds for its turn shows as slow, and clears when it goes.
        var busy = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        List<QuotaWait> slow = [];
        busy.SetObserver(state => slow.Add(state));
        await busy.AcquireAsync(2_300);
        Assert.Contains(QuotaWait.Slow, slow);
        Assert.Equal(QuotaWait.None, slow[^1]);
    }

    [Fact]
    public async Task ARateLimitedAnswerReachesTheGovernorFromTheClient()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        var server = new StubHandler(_ => StubResponse.Json(
            ErrorBody(429, "rateLimitExceeded"),
            429,
            new Dictionary<string, string> { ["Retry-After"] = "40" }));
        var client = new GmailClient(new FakeTokens(), new HttpClient(server), governor: governor, retry: RetryPolicy.None, clock: fake.Clock);
        await Fails(() => client.GetProfileAsync());
        Assert.Equal(40, governor.CooldownRemaining);
        Assert.Equal(QuotaGovernor.BackgroundPause, client.BackgroundPauseRemaining);
    }
}
