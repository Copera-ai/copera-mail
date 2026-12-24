using System.Net;
using GNative.Core.Gmail;

namespace GNative.Core.Tests.Gmail;

/// <summary>A clock whose sleep only advances virtual time and records the request.</summary>
internal sealed class FakeClock
{
    private readonly object _gate = new();
    private double _time;
    private readonly List<double> _sleeps = [];

    public FakeClock()
    {
        Clock = new GmailClock(
            () =>
            {
                lock (_gate)
                {
                    return _time;
                }
            },
            (seconds, _) =>
            {
                lock (_gate)
                {
                    _sleeps.Add(seconds);
                    _time += seconds;
                }

                return Task.CompletedTask;
            });
    }

    public GmailClock Clock { get; }

    public IReadOnlyList<double> Sleeps
    {
        get
        {
            lock (_gate)
            {
                return [.. _sleeps];
            }
        }
    }

    public double Time
    {
        get
        {
            lock (_gate)
            {
                return _time;
            }
        }
    }

    public void Advance(double seconds)
    {
        lock (_gate)
        {
            _time += seconds;
        }
    }
}

internal sealed class FakeTokens : IAccessTokenProvider
{
    private int _invalidations;
    private int _issued;

    public int Invalidations => Volatile.Read(ref _invalidations);

    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) =>
        Task.FromResult("token-" + Interlocked.Increment(ref _issued));

    public void InvalidateAccessToken() => Interlocked.Increment(ref _invalidations);
}

/// <summary>Thread-safe counter for stub handlers.</summary>
internal sealed class CallCounter
{
    private int _value = -1;

    /// <summary>Returns the current count, then increments it.</summary>
    public int Next() => Interlocked.Increment(ref _value);
}

internal sealed record RecordedRequest(string Method, Uri Url, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string BodyText => System.Text.Encoding.UTF8.GetString(Body);

    public string Path => Url.AbsolutePath;

    public string Query => Url.Query.TrimStart('?');
}

internal sealed record StubResponse(int Status = 200, IReadOnlyDictionary<string, string>? Headers = null, byte[]? Body = null)
{
    public static StubResponse Json(string json, int status = 200, IReadOnlyDictionary<string, string>? headers = null)
    {
        var merged = new Dictionary<string, string>(headers ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        merged.TryAdd("Content-Type", "application/json");
        return new StubResponse(status, merged, System.Text.Encoding.UTF8.GetBytes(json));
    }
}

/// <summary>A fake HTTP server behind an <see cref="HttpClient"/>: no network, one handler per test.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<RecordedRequest, StubResponse> _handler;
    private readonly List<RecordedRequest> _recorded = [];

    public StubHandler(Func<RecordedRequest, StubResponse> handler) => _handler = handler;

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_recorded)
            {
                return [.. _recorded];
            }
        }
    }

    /// <summary>Answers with each response in turn (the last one repeats).</summary>
    public static StubHandler Sequence(params StubResponse[] responses)
    {
        var counter = new CallCounter();
        return new StubHandler(_ => responses[Math.Min(counter.Next(), responses.Length - 1)]);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        var body = Array.Empty<byte>();
        if (request.Content is { } content)
        {
            foreach (var header in content.Headers)
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }

            body = await content.ReadAsByteArrayAsync(cancellationToken);
        }

        var recorded = new RecordedRequest(request.Method.Method, request.RequestUri!, headers, body);
        lock (_recorded)
        {
            _recorded.Add(recorded);
        }

        var answer = _handler(recorded);
        var response = new HttpResponseMessage((HttpStatusCode)answer.Status) { Content = new ByteArrayContent(answer.Body ?? []) };
        foreach (var (name, value) in answer.Headers ?? new Dictionary<string, string>())
        {
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }
}

internal sealed record TestClient(GmailClient Client, StubHandler Server, FakeClock Clock, FakeTokens Tokens);

internal static class TestHelpers
{
    public static TestClient MakeClient(Func<RecordedRequest, StubResponse> handler, RetryPolicy? retry = null, QuotaConfig? config = null) =>
        MakeClient(new StubHandler(handler), retry, config);

    public static TestClient MakeClient(StubHandler server, RetryPolicy? retry = null, QuotaConfig? config = null)
    {
        var clock = new FakeClock();
        var tokens = new FakeTokens();
        var governor = config is null ? QuotaGovernor.Unlimited(clock.Clock) : new QuotaGovernor(config, clock.Clock);
        var client = new GmailClient(
            tokens,
            new HttpClient(server),
            governor: governor,
            retry: retry ?? new RetryPolicy { Jitter = false },
            clock: clock.Clock);
        return new TestClient(client, server, clock, tokens);
    }

    public static string ErrorBody(int status, string reason, string message = "failed") =>
        $"{{\"error\":{{\"code\":{status},\"message\":\"{message}\",\"errors\":[{{\"reason\":\"{reason}\"}}],\"status\":\"X\"}}}}";

    public static async Task<GmailException> Fails(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (GmailException error)
        {
            return error;
        }

        Assert.Fail("expected a GmailException");
        throw new InvalidOperationException("unreachable");
    }
}
