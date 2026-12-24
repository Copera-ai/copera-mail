using GNative.Core.Gmail;
using static GNative.Core.Tests.Gmail.TestHelpers;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports the <c>Retry</c> suite of <c>QuotaRetryTests.swift</c>.</summary>
public class RetryTests
{
    private static StubResponse RateLimited() => StubResponse.Json(ErrorBody(429, "rateLimitExceeded"), 429);

    private static StubResponse ServerError() => StubResponse.Json(ErrorBody(503, "backendError"), 503);

    private static StubResponse Ok() => StubResponse.Json("{\"emailAddress\":\"a@example.test\"}");

    [Fact]
    public async Task BackoffDoublesUntilSuccess()
    {
        var test = MakeClient(StubHandler.Sequence(RateLimited(), ServerError(), RateLimited(), Ok()));
        var profile = await test.Client.GetProfileAsync();
        Assert.Equal("a@example.test", profile.EmailAddress);
        Assert.Equal([1d, 2d, 4d], test.Clock.Sleeps);
        Assert.Equal(4, test.Server.Requests.Count);
    }

    [Fact]
    public async Task GivesUpAfterMaxRetriesAndChargesEachAttempt()
    {
        var test = MakeClient(StubHandler.Sequence(ServerError()), new RetryPolicy { MaxRetries = 3, Jitter = false });
        await Fails(() => test.Client.GetProfileAsync());
        Assert.Equal(4, test.Server.Requests.Count);
        Assert.Equal([1d, 2d, 4d], test.Clock.Sleeps);
        Assert.Equal(4 * GmailCost.GetProfile, test.Client.UnitsCharged);
    }

    [Fact]
    public void DelayIsCappedAndJittered()
    {
        var policy = new RetryPolicy { MaxRetries = 10, MinDelay = 1, MaxDelay = 8, Factor = 2, Jitter = true, Random = () => 0.5 };
        var error = GmailException.FromApi(new ApiError("x", 503, null, "m"));
        Assert.Equal(1.5, policy.Delay(0, error));
        Assert.Equal(12, policy.Delay(5, error));
        Assert.Null(new RetryPolicy { MaxRetries = 1 }.Delay(1, error));
    }

    [Fact]
    public async Task RetryAfterRaisesTheWaitOrStopsTheRetries()
    {
        var slow = StubResponse.Json(ErrorBody(429, "rateLimitExceeded"), 429, new Dictionary<string, string> { ["Retry-After"] = "7" });
        var test = MakeClient(StubHandler.Sequence(slow, Ok()));
        await test.Client.GetProfileAsync();
        Assert.Equal([7d], test.Clock.Sleeps);

        var tooLong = StubResponse.Json(ErrorBody(429, "rateLimitExceeded"), 429, new Dictionary<string, string> { ["Retry-After"] = "600" });
        var giveUp = MakeClient(StubHandler.Sequence(tooLong, Ok()));
        var error = await Fails(() => giveUp.Client.GetProfileAsync());
        Assert.Equal(600, error.RetryAfter);
        Assert.Single(giveUp.Server.Requests);
    }

    [Fact]
    public async Task PermanentErrorsAreNotRetried()
    {
        var forbidden = StubResponse.Json(ErrorBody(403, "insufficientPermissions"), 403);
        var test = MakeClient(StubHandler.Sequence(forbidden));
        await Fails(() => test.Client.GetProfileAsync());
        Assert.Single(test.Server.Requests);
        Assert.Empty(test.Clock.Sleeps);
    }

    [Fact]
    public async Task Rate403IsRetried()
    {
        var test = MakeClient(StubHandler.Sequence(StubResponse.Json(ErrorBody(403, "userRateLimitExceeded"), 403), Ok()));
        await test.Client.GetProfileAsync();
        Assert.Equal(2, test.Server.Requests.Count);
    }

    [Fact]
    public async Task NetworkFailuresAreRetried()
    {
        var calls = new CallCounter();
        var test = MakeClient(_ =>
        {
            if (calls.Next() < 2)
            {
                throw new HttpRequestException(HttpRequestError.Unknown, "connection lost");
            }

            return Ok();
        });
        await test.Client.GetProfileAsync();
        Assert.Equal(3, test.Server.Requests.Count);
    }

    [Fact]
    public async Task SendNeverRepeatsAnApiAnswer()
    {
        foreach (var response in new[] { ServerError(), RateLimited() })
        {
            var test = MakeClient(StubHandler.Sequence(response, StubResponse.Json("{\"id\":\"m\"}")));
            await Fails(() => test.Client.SendMessageAsync("x"u8.ToArray()));
            Assert.Single(test.Server.Requests);
        }
    }

    [Fact]
    public async Task SendRepeatsWhenNothingLeft()
    {
        var calls = new CallCounter();
        var test = MakeClient(_ => calls.Next() == 0
            ? throw new HttpRequestException(HttpRequestError.ConnectionError, "refused")
            : StubResponse.Json("{\"id\":\"m\"}"));
        await test.Client.SendMessageAsync("x"u8.ToArray());
        Assert.Equal(2, test.Server.Requests.Count);
    }

    [Fact]
    public async Task CreateRetriesRateLimitButNotServerErrors()
    {
        var limited = MakeClient(StubHandler.Sequence(RateLimited(), StubResponse.Json("{\"id\":\"L\",\"name\":\"n\"}")));
        await limited.Client.CreateLabelAsync(new GmailLabel { Name = "n" });
        Assert.Equal(2, limited.Server.Requests.Count);

        var failing = MakeClient(StubHandler.Sequence(ServerError(), StubResponse.Json("{\"id\":\"L\",\"name\":\"n\"}")));
        await Fails(() => failing.Client.CreateLabelAsync(new GmailLabel { Name = "n" }));
        Assert.Single(failing.Server.Requests);
    }

    [Fact]
    public async Task UnauthorizedRenewsTheTokenOnce()
    {
        var unauthorized = StubResponse.Json(ErrorBody(401, "UNAUTHENTICATED"), 401);
        var test = MakeClient(StubHandler.Sequence(unauthorized, Ok()));
        await test.Client.GetProfileAsync();
        Assert.Equal(1, test.Tokens.Invalidations);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], test.Server.Requests.Select(request => request.Headers["Authorization"]));
        Assert.Empty(test.Clock.Sleeps);

        var stuck = MakeClient(StubHandler.Sequence(unauthorized));
        await Fails(() => stuck.Client.GetProfileAsync());
        Assert.Equal(1, stuck.Tokens.Invalidations);
        Assert.Equal(2, stuck.Server.Requests.Count);
    }

    [Fact]
    public void FailureClassification()
    {
        static Failure Classify(int status, string? reason) => GmailException.FromApi(new ApiError("x", status, reason, "m")).Failure;

        Assert.Equal(Failure.RateLimited, Classify(429, null));
        Assert.Equal(Failure.RateLimited, Classify(403, "RATE_LIMIT_EXCEEDED"));
        Assert.Equal(Failure.RateLimited, Classify(403, "rate-limit-exceeded"));
        Assert.Equal(Failure.Permanent, Classify(403, "insufficientPermissions"));
        Assert.Equal(Failure.Permanent, Classify(403, "dailyLimitExceeded"));
        Assert.Equal(Failure.Permanent, Classify(429, "dailyLimitExceeded"));
        Assert.Equal(Failure.Ambiguous, Classify(500, null));
        Assert.Equal(Failure.Ambiguous, Classify(408, null));
        Assert.Equal(Failure.Permanent, Classify(404, "notFound"));
        Assert.Equal(Failure.NeverSent, GmailException.FromTransport("x", TransportKind.Connect, string.Empty).Failure);
        Assert.Equal(Failure.NeverSent, GmailException.FromAuth(string.Empty, transient: true).Failure);
        Assert.Equal(Failure.Permanent, GmailException.FromAuth(string.Empty, transient: false).Failure);
    }

    [Fact]
    public async Task ACancelledCallNeverRetries()
    {
        using var cancellation = new CancellationTokenSource();
        var test = MakeClient(_ =>
        {
            cancellation.Cancel();
            throw new HttpRequestException(HttpRequestError.Unknown, "lost");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => test.Client.GetProfileAsync(cancellationToken: cancellation.Token));
    }
}
