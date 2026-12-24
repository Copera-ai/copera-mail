using GNative.Core.Push;

namespace GNative.Core.Tests.Push;

/// <summary>Ports <c>PushClientTests.swift</c> (same 17 scenarios, same order).</summary>
public class PushClientTests
{
    private const string Email = "alice@example.test";
    private const string Device = "0b8f1c52-6f0e-4b7a-9d3a-2f6f1c1a7e11";

    private static readonly PushConfig LongTimers = new()
    {
        KeepaliveInterval = TimeSpan.FromSeconds(1_000),
        KeepaliveTimeout = TimeSpan.FromSeconds(1_000),
        ReadyTimeout = TimeSpan.FromSeconds(1_000),
    };

    private static PushClient MakeClient(FakeRelay relay, TokenLog? tokens = null, TestSleeper? sleeper = null, PushConfig? config = null) =>
        new(
            Email,
            Device,
            (tokens ?? new TokenLog()).Provider,
            config ?? LongTimers,
            relay,
            new ReconnectPolicy { Jitter = static () => 1 },
            (sleeper ?? new TestSleeper()).Sleep);

    private static (SignalLog Log, PushClient Client) Run(PushClient client)
    {
        var log = new SignalLog(client);
        client.Start();
        return (log, client);
    }

    private static Dictionary<string, string> Query(Uri url) =>
        url.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    private static bool IsReady(PushSignal s) => s is PushSignal.Ready;

    [Fact]
    public async Task ConnectsWithTheAccountHashDeviceAndBearer()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        var attempt = Assert.Single(relay.Attempts);
        Assert.Equal("test-id-token", attempt.Bearer);
        Assert.Equal("/v1/push", attempt.Url.AbsolutePath);
        var query = Query(attempt.Url);
        Assert.Equal(PushAccount.Hash(Email), query["account"]);
        Assert.Equal(Device, query["device"]);
        await client.StopAsync();
    }

    [Fact]
    public async Task ReadyAndChangedBecomeSignals()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready, Frames.Changed("100"), Frames.Changed("101")]));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(s => s.OfType<PushSignal.Changed>().Count() == 2));
        Assert.Equal(["100", "101"], log.Changes);
        Assert.Equal(1, log.ReadyCount);
        await client.StopAsync();
    }

    [Fact]
    public async Task ADroppedConnectionReconnectsWithBackoffAndTheSameDevice()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]), new RelayPlan.Accept([Frames.Ready]));
        var (log, client) = Run(MakeClient(relay, sleeper: new TestSleeper()));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        relay.Connections[0].Drop(1006);
        Assert.True(await log.WaitAsync(s => s.Count(IsReady) == 2));
        Assert.Equal([1d], log.Waits);
        Assert.Single(relay.Attempts.Select(a => a.Url).Distinct());
        await client.StopAsync();
    }

    [Fact]
    public async Task EveryReadyIsARecoverySignal()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]), new RelayPlan.Accept([Frames.Ready]), new RelayPlan.Accept([Frames.Ready]));
        var (log, client) = Run(MakeClient(relay));
        for (var index = 0; index < 2; index++)
        {
            var expected = index + 1;
            Assert.True(await log.WaitAsync(s => s.Count(IsReady) == expected));
            relay.Connections[index].Drop(1011);
        }

        Assert.True(await log.WaitAsync(s => s.Count(IsReady) == 3));
        await client.StopAsync();
    }

    [Fact]
    public async Task CloseCode4401ReconnectsAtOnceWithAFreshToken()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]), new RelayPlan.Accept([Frames.Ready]));
        var tokens = new TokenLog();
        var (log, client) = Run(MakeClient(relay, tokens));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        relay.Connections[0].Drop(4401);
        Assert.True(await log.WaitAsync(s => s.Count(IsReady) == 2));
        Assert.Equal([false, true], tokens.Calls);
        Assert.Empty(log.Waits);
        await client.StopAsync();
    }

    [Fact]
    public async Task CloseCode4001StopsWithoutReconnecting()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        relay.Connections[0].Drop(4001);
        Assert.True(await log.WaitAsync(_ => log.HasState(new PushState.Stopped(PushStopReason.Replaced))));
        await Task.Delay(50);
        Assert.Single(relay.Attempts);
        await client.StopAsync();
    }

    [Fact]
    public async Task TooManyConnectionsWaitsAtLeastRetryAfterAndKeepsTheToken()
    {
        var relay = new FakeRelay(new RelayPlan.Reject(429, 30), new RelayPlan.Accept([Frames.Ready]));
        var tokens = new TokenLog();
        var (log, client) = Run(MakeClient(relay, tokens));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        Assert.Equal([30d], log.Waits);
        Assert.Equal([false, false], tokens.Calls);
        await client.StopAsync();
    }

    [Fact]
    public async Task AnExpiredTokenIsRenewedOnceThenBackedOff()
    {
        var relay = new FakeRelay(new RelayPlan.Reject(401, null), new RelayPlan.Reject(401, null), new RelayPlan.Accept([Frames.Ready]));
        var tokens = new TokenLog();
        var (log, client) = Run(MakeClient(relay, tokens));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        Assert.Equal([false, true, true], tokens.Calls);
        Assert.Equal([1d], log.Waits);
        await client.StopAsync();
    }

    [Fact]
    public async Task ClientBugsStopForGood()
    {
        var relay = new FakeRelay(new RelayPlan.Reject(403, null));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(_ => log.HasState(new PushState.Stopped(PushStopReason.Rejected(403)))));
        Assert.Single(relay.Attempts);
        await client.StopAsync();
    }

    [Fact]
    public async Task OfflineKeepsRetryingWithGrowingDelays()
    {
        var relay = new FakeRelay(new RelayPlan.Offline(), new RelayPlan.Offline(), new RelayPlan.Offline(), new RelayPlan.Accept([Frames.Ready]));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        Assert.Equal([1d, 2d, 4d], log.Waits);
        await client.StopAsync();
    }

    [Fact]
    public async Task ATokenFailureBacksOffAndTriesAgain()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]));
        var calls = 0;
        var client = new PushClient(
            Email,
            Device,
            (_, _) => Interlocked.Increment(ref calls) == 1
                ? throw new PushTransportException("no token")
                : Task.FromResult("t"),
            LongTimers,
            relay,
            new ReconnectPolicy { Jitter = static () => 1 },
            new TestSleeper().Sleep);
        var (log, _) = Run(client);
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        Assert.Single(relay.Attempts);
        await client.StopAsync();
    }

    [Fact]
    public async Task ANewerProtocolStopsTheClient()
    {
        var relay = new FakeRelay(new RelayPlan.Accept(["{\"type\":\"ready\",\"protocol\":2}"]));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(_ => log.HasState(new PushState.Stopped(PushStopReason.UpdateRequired))));
        Assert.Equal(0, log.ReadyCount);
        await client.StopAsync();
    }

    [Fact]
    public async Task GarbageFramesAndErrorMessagesAreIgnored()
    {
        var relay = new FakeRelay(new RelayPlan.Accept(["nope", "{\"type\":\"error\",\"code\":\"unknown_type\"}", Frames.Ready, Frames.Changed("5")]));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(s => s.OfType<PushSignal.Changed>().Any()));
        Assert.Single(relay.Attempts);
        await client.StopAsync();
    }

    [Fact]
    public async Task AConnectionThatNeverSaysReadyIsClosedAndRetried()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([]), new RelayPlan.Accept([Frames.Ready]));
        // ReadyTimeout (5 s) returns at once, so the silent first connection is closed.
        var config = new PushConfig
        {
            KeepaliveInterval = TimeSpan.FromSeconds(1_000),
            KeepaliveTimeout = TimeSpan.FromSeconds(1_000),
            ReadyTimeout = TimeSpan.FromSeconds(5),
        };
        var (log, client) = Run(MakeClient(relay, config: config));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        Assert.Equal(1000, relay.Connections[0].ClosedWith);
        await client.StopAsync();
    }

    [Fact]
    public async Task AMissingTestOkClosesTheConnectionAndReconnects()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]), new RelayPlan.Accept([Frames.Ready]));
        // ReadyTimeout 3 gives the ready frame 20 ms; interval 1 and timeout 2 return at once: the test goes out and no answer comes.
        var config = new PushConfig
        {
            KeepaliveInterval = TimeSpan.FromSeconds(1),
            KeepaliveTimeout = TimeSpan.FromSeconds(2),
            ReadyTimeout = TimeSpan.FromSeconds(3),
        };
        var (log, client) = Run(MakeClient(relay, sleeper: new TestSleeper(3), config: config));
        Assert.True(await log.WaitAsync(s => s.Count(IsReady) >= 2));
        Assert.Contains(PushCodec.TestFrame, relay.Connections[0].Sent);
        await client.StopAsync();
    }

    [Fact]
    public async Task AnAnsweredTestKeepsTheConnectionOpen()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready], AutoPong: true));
        var config = new PushConfig
        {
            KeepaliveInterval = TimeSpan.FromSeconds(1),
            KeepaliveTimeout = TimeSpan.FromSeconds(2),
            ReadyTimeout = TimeSpan.FromSeconds(3),
        };
        var (log, client) = Run(MakeClient(relay, sleeper: new TestSleeper(2, 3), config: config));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        await Task.Delay(150);
        Assert.Single(relay.Attempts);
        Assert.True(relay.Connections[0].Sent.Count >= 2);
        await client.StopAsync();
    }

    [Fact]
    public async Task ReconnectNowSkipsTheBackoff()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]), new RelayPlan.Accept([Frames.Ready]));
        var (log, client) = Run(MakeClient(relay, sleeper: new TestSleeper()));
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        await client.ReconnectNowAsync();
        Assert.True(await log.WaitAsync(s => s.Count(IsReady) == 2));
        Assert.Empty(log.Waits);
        await client.StopAsync();
    }

    [Fact]
    public async Task StopClosesTheSocketAndCompletesTheStream()
    {
        var relay = new FakeRelay(new RelayPlan.Accept([Frames.Ready]));
        var client = MakeClient(relay);
        var log = new SignalLog(client);
        client.Start();
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        await client.StopAsync();
        await log.Drained;
        Assert.Equal(1000, relay.Connections[0].ClosedWith);
        Assert.Equal(PushStopReason.Stopped, log.StopReason);
    }

    // The tests below have no Swift counterpart.

    [Fact]
    public async Task StopAfterTheClientAlreadyStoppedItselfIsHarmless()
    {
        var relay = new FakeRelay(new RelayPlan.Reject(403, null));
        var (log, client) = Run(MakeClient(relay));
        Assert.True(await log.WaitAsync(_ => log.HasState(new PushState.Stopped(PushStopReason.Rejected(403)))));
        await client.StopAsync();
        await client.StopAsync();
        await log.Drained;
        Assert.Equal(PushStopReason.Rejected(403), log.StopReason);
    }

    [Fact]
    public async Task StopDuringABackoffWaitEndsAtOnce()
    {
        var relay = new FakeRelay(new RelayPlan.Offline());
        // Backoff delays of 1000 s or more never return in the test sleeper: only the cancel can end the wait.
        var policy = new ReconnectPolicy { Jitter = static () => 1, Base = TimeSpan.FromSeconds(2_000), Maximum = TimeSpan.FromSeconds(2_000) };
        var client = new PushClient(Email, Device, new TokenLog().Provider, LongTimers, relay, policy, new TestSleeper().Sleep);
        var log = new SignalLog(client);
        client.Start();
        Assert.True(await log.WaitAsync(_ => log.Waits.Length == 1));
        await client.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await log.Drained;
        Assert.Equal(PushStopReason.Stopped, log.StopReason);
    }

    [Fact]
    public async Task ReconnectNowDuringABackoffWaitReconnectsAtOnce()
    {
        var relay = new FakeRelay(new RelayPlan.Offline(), new RelayPlan.Accept([Frames.Ready]));
        var policy = new ReconnectPolicy { Jitter = static () => 1, Base = TimeSpan.FromSeconds(2_000), Maximum = TimeSpan.FromSeconds(2_000) };
        var client = new PushClient(Email, Device, new TokenLog().Provider, LongTimers, relay, policy, new TestSleeper().Sleep);
        var log = new SignalLog(client);
        client.Start();
        Assert.True(await log.WaitAsync(_ => log.Waits.Length == 1));
        await client.ReconnectNowAsync();
        Assert.True(await log.WaitAsync(s => s.Any(IsReady)));
        await client.StopAsync();
    }
}
