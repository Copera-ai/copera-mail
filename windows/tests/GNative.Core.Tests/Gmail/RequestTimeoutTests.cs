using System.Diagnostics;
using GNative.Core.Gmail;
using static GNative.Core.Tests.Gmail.TestHelpers;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports <c>RequestTimeoutTests.swift</c>.</summary>
public class RequestTimeoutTests
{
    /// <summary>A connection that accepts the request and then says nothing.</summary>
    private sealed class SilentHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public async Task ARequestThatNeverAnswersFailsAsATimeout()
    {
        var client = new GmailClient(
            new FakeTokens(),
            new HttpClient(new SilentHandler()),
            requestTimeout: 0.2,
            governor: QuotaGovernor.Unlimited(GmailClock.System),
            retry: RetryPolicy.None);
        var started = Stopwatch.StartNew();
        var error = await Fails(() => client.GetProfileAsync());
        Assert.Equal(GmailErrorKind.Transport, error.Kind);
        Assert.Equal(TransportKind.Timeout, error.Transport);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CancellingTheCallerStopsAStalledRequestAsCancellationNotATimeout()
    {
        var client = new GmailClient(
            new FakeTokens(),
            new HttpClient(new SilentHandler()),
            requestTimeout: 30,
            governor: QuotaGovernor.Unlimited(GmailClock.System),
            retry: RetryPolicy.None);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetProfileAsync(cancellation.Token));
    }

    [Fact]
    public void TheProductionClientHasNoCookiesAndAShortConnectTimeoutAndLeavesTheRequestTimeoutToTheClient()
    {
        using var handler = GmailClient.CreateHandler();
        Assert.False(handler.UseCookies);
        Assert.True(handler.ConnectTimeout <= TimeSpan.FromSeconds(30));
        using var http = GmailClient.CreateHttpClient();
        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);
    }
}
