using GNative.Core.Push;

namespace GNative.Core.Tests.Push;

/// <summary>Ports <c>ReconnectPolicyTests.swift</c>.</summary>
public class ReconnectPolicyTests
{
    private static ReconnectPolicy Policy() => new() { Jitter = static () => 1 };

    private static ReconnectDecision.Reconnect Reconnect(double seconds, bool freshToken) =>
        new ReconnectDecision.Reconnect(TimeSpan.FromSeconds(seconds), freshToken);

    private static double? DelaySeconds(ReconnectDecision decision) =>
        decision is ReconnectDecision.Reconnect reconnect ? reconnect.Delay.TotalSeconds : null;

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    [Fact]
    public void BackoffDoublesUpToTheCap()
    {
        var policy = Policy();
        var delays = Enumerable.Range(0, 9).Select(_ => DelaySeconds(policy.OnNetworkFailure())).ToArray();
        Assert.Equal(new double?[] { 1, 2, 4, 8, 16, 32, 60, 60, 60 }, delays);
    }

    [Fact]
    public void JitterStaysBetweenHalfAndFull()
    {
        var policy = new ReconnectPolicy();
        for (var i = 0; i < 50; i++)
        {
            policy.MarkReady();
            var value = DelaySeconds(policy.OnNetworkFailure()) ?? -1;
            Assert.InRange(value, 0.5, 1);
        }
    }

    [Fact]
    public void ReadyResetsTheBackoff()
    {
        var policy = Policy();
        policy.OnNetworkFailure();
        policy.OnNetworkFailure();
        policy.MarkReady();
        Assert.Equal(1, DelaySeconds(policy.OnNetworkFailure()));
    }

    [Fact]
    public void AStableConnectionResetsTheBackoffOnClose()
    {
        var policy = Policy();
        policy.OnNetworkFailure();
        policy.OnNetworkFailure();
        Assert.Equal(1, DelaySeconds(policy.OnClose(1006, Seconds(31))));
        Assert.Equal(2, DelaySeconds(policy.OnClose(1006, Seconds(1))));
    }

    [Fact]
    public void ReplacedConnectionDoesNotReconnect()
    {
        Assert.Equal(new ReconnectDecision.GiveUp(PushStopReason.Replaced), Policy().OnClose(4001, Seconds(5)));
    }

    [Fact]
    public void ReauthReconnectsAtOnceWithAFreshTokenTwiceThenBacksOff()
    {
        var policy = Policy();
        Assert.Equal(Reconnect(0, true), policy.OnClose(4401, Seconds(3_600)));
        Assert.Equal(Reconnect(0, true), policy.OnClose(4401, Seconds(3_600)));
        Assert.Equal(Reconnect(1, true), policy.OnClose(4401, Seconds(3_600)));
        policy.MarkReady();
        Assert.Equal(Reconnect(0, true), policy.OnClose(4401, Seconds(3_600)));
    }

    [Theory]
    [InlineData(4008)]
    [InlineData(1011)]
    [InlineData(1006)]
    [InlineData(1000)]
    [InlineData(4999)]
    [InlineData(null)]
    public void OtherClosesBackOffWithoutRenewingTheToken(int? code)
    {
        var policy = Policy();
        Assert.Equal(Reconnect(1, false), policy.OnClose(code, Seconds(1)));
        Assert.Equal(Reconnect(2, false), policy.OnClose(code, Seconds(1)));
    }

    [Fact]
    public void TooManyConnectionsHonoursRetryAfterAsAMinimum()
    {
        var policy = Policy();
        Assert.Equal(Reconnect(30, false), policy.OnRejected(429, Seconds(30)));
        Assert.Equal(Reconnect(2, false), policy.OnRejected(429, Seconds(1)));
        Assert.Equal(Reconnect(4, false), policy.OnRejected(429, null));
    }

    [Fact]
    public void RetryAfterIsCapped()
    {
        Assert.Equal(Reconnect(600, false), Policy().OnRejected(503, Seconds(86_400)));
    }

    [Fact]
    public void UnauthorizedRetriesOnceAtOnceWithANewToken()
    {
        var policy = Policy();
        Assert.Equal(Reconnect(0, true), policy.OnRejected(401, null));
        Assert.Equal(Reconnect(1, true), policy.OnRejected(401, null));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(426)]
    public void ClientBugsStop(int status)
    {
        Assert.Equal(new ReconnectDecision.GiveUp(PushStopReason.Rejected(status)), Policy().OnRejected(status, null));
    }

    [Fact]
    public void ServerErrorsBackOff()
    {
        Assert.Equal(Reconnect(1, false), Policy().OnRejected(500, null));
    }
}
