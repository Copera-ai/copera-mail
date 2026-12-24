using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace GNative.Core.AI;

/// <summary>The HTTP client the providers use by default: no cookies, no cache. Tests and the app inject their own <see cref="HttpClient"/>.</summary>
public static class AISession
{
    /// <summary>
    /// A client without cookies or credentials. Its own timeout is off: the idle watchdog owns the deadlines (a streamed answer can
    /// legitimately last minutes). The caller owns and disposes it (one per app is enough).
    /// </summary>
    public static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false };
        return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }
}

/// <summary>The common part of the HTTP providers: error mapping and SSE streaming with an idle deadline.</summary>
internal static class AIHttp
{
    /// <summary>How long to wait for any byte (headers or body chunk) before giving up.</summary>
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(60);

    private const int ReadBufferSize = 8192;

    /// <summary>
    /// The exception to throw for a failure caught while a call was running. Cancellation by the caller stays as it is; a deadline
    /// is <see cref="AIError.Timeout"/>; the rest is a network failure. The message of the original is dropped on purpose (it
    /// carries the URL).
    /// </summary>
    public static Exception MapException(Exception error, bool timedOut, CancellationToken caller)
    {
        if (error is AIException)
        {
            return error;
        }

        if (caller.IsCancellationRequested)
        {
            return error is OperationCanceledException ? error : new OperationCanceledException(caller);
        }

        if (timedOut)
        {
            return new AIException(AIError.Timeout);
        }

        // HttpClient's own timeout (a TaskCanceledException caused by a TimeoutException) is also a timeout.
        if (error is OperationCanceledException { InnerException: TimeoutException })
        {
            return new AIException(AIError.Timeout);
        }

        return new AIException(AIError.Network);
    }

    public static AIError? MapStatus(HttpResponseMessage response)
    {
        var code = (int)response.StatusCode;
        return code switch
        {
            >= 200 and < 300 => null,
            401 or 403 => AIError.Unauthorized,
            429 => AIError.RateLimited(RetryAfter(response)),
            _ => AIError.Http(code),
        };
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Retry-After", out var values)
            && int.TryParse(values.FirstOrDefault()?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return TimeSpan.FromSeconds(seconds);
        }

        return null;
    }

    /// <summary>
    /// Sends the request and reads the SSE answer. <paramref name="parser"/> turns each event into chunks; <c>Done</c> ends the
    /// stream. <paramref name="fallback"/> is the same request without fast mode: if the first gets a 429 it is sent instead,
    /// announced with <see cref="SpeedReport.FellBackToStandard"/>.
    /// </summary>
    public static IAsyncEnumerable<AIChunk> Stream(
        HttpClient client,
        Func<HttpRequestMessage> request,
        Func<HttpRequestMessage>? fallback,
        TimeSpan idle,
        ISseEventParser parser,
        CancellationToken cancellationToken) =>
        StreamGuard.Run(idle, null, (activity, token) => Read(client, request, fallback, parser, activity, token), cancellationToken);

    private static async IAsyncEnumerable<AIChunk> Read(
        HttpClient client,
        Func<HttpRequestMessage> request,
        Func<HttpRequestMessage>? fallback,
        ISseEventParser parser,
        StreamActivity activity,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var response = await Open(client, request(), cancellationToken);
        try
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests && fallback is not null)
            {
                response.Dispose();
                yield return AIChunk.Speed(SpeedReport.FellBackToStandard);
                activity.Touch();
                response = await Open(client, fallback(), cancellationToken);
            }

            if (MapStatus(response) is { } error)
            {
                throw new AIException(error);
            }

            var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (body)
            {
                var sse = new SseParser();
                var buffer = new byte[ReadBufferSize];
                while (true)
                {
                    var read = await body.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                    {
                        break;
                    }

                    activity.Touch();
                    foreach (var sseEvent in sse.Push(buffer.AsSpan(0, read)))
                    {
                        foreach (var chunk in parser.Parse(sseEvent))
                        {
                            yield return chunk;
                            if (chunk is AIChunk.DoneChunk)
                            {
                                yield break;
                            }
                        }
                    }
                }
            }

            throw new AIException(AIError.BadResponse("stream ended before completion"));
        }
        finally
        {
            response.Dispose();
        }
    }

    private static async Task<HttpResponseMessage> Open(HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
    }

    /// <summary>A GET that returns a JSON object, with a deadline (model listing).</summary>
    public static async Task<JsonObject> GetJsonAsync(
        HttpClient client, Func<HttpRequestMessage> request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        byte[] data;
        try
        {
            using var message = request();
            using var response = await client.SendAsync(message, deadline.Token);
            if (MapStatus(response) is { } error)
            {
                throw new AIException(error);
            }

            data = await response.Content.ReadAsByteArrayAsync(deadline.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            throw MapException(error, deadline.IsCancellationRequested, cancellationToken);
        }

        return JsonNav.ParseObject(data) ?? throw new AIException(AIError.BadResponse("invalid JSON in the model list"));
    }

    /// <summary>A header value on the request or its content (tests and diagnostics).</summary>
    public static string? HeaderValue(HttpRequestMessage message, string name)
    {
        if (message.Headers.TryGetValues(name, out var values) || (message.Content?.Headers.TryGetValues(name, out values) ?? false))
        {
            return string.Join(",", values!);
        }

        return null;
    }

    /// <summary>JSON content with the exact media type <c>application/json</c> (no charset suffix).</summary>
    public static StringContent JsonContent(string json) =>
        new(json, new System.Text.UTF8Encoding(false), new MediaTypeHeaderValue("application/json"));
}
