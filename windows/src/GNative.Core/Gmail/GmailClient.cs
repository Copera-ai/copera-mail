using System.Net;
using System.Net.Http.Headers;

namespace GNative.Core.Gmail;

/// <summary>What the transport read from one HTTP answer.</summary>
internal sealed record HttpReply(int Status, byte[] Body, string? RetryAfter, string? ContentType);

/// <summary>Typed client of the Gmail and People APIs for <b>one</b> account: quota governor, retry with backoff, 401 renewal.</summary>
public sealed partial class GmailClient
{
    public static Uri DefaultGmailHost { get; } = new("https://gmail.googleapis.com");

    public static Uri DefaultPeopleHost { get; } = new("https://people.googleapis.com");

    private readonly IAccessTokenProvider _tokens;
    private readonly HttpClient _http;

    /// <summary>
    /// A request that has not answered in this long (seconds) fails as a timeout (and is retried like one), so a stalled connection can never
    /// hold a sync cycle or a page load open.
    /// </summary>
    private readonly double _requestTimeout;
    private readonly QuotaGovernor _governor;
    private readonly RetryPolicy _retry;
    private readonly GmailClock _clock;
    private readonly Uri _gmailHost;
    private readonly Uri _peopleHost;

    /// <param name="http">Injected and not disposed here. Give it an infinite <see cref="HttpClient.Timeout"/>: the client enforces <paramref name="requestTimeout"/> itself.</param>
    public GmailClient(
        IAccessTokenProvider tokens,
        HttpClient http,
        double requestTimeout = 45,
        QuotaGovernor? governor = null,
        RetryPolicy? retry = null,
        GmailClock? clock = null,
        Uri? gmailHost = null,
        Uri? peopleHost = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(http);
        _tokens = tokens;
        _http = http;
        _requestTimeout = requestTimeout;
        _clock = clock ?? GmailClock.System;
        _governor = governor ?? new QuotaGovernor(clock: _clock);
        _retry = retry ?? RetryPolicy.Standard;
        _gmailHost = gmailHost ?? DefaultGmailHost;
        _peopleHost = peopleHost ?? DefaultPeopleHost;
    }

    /// <summary>How long the background download must keep away after a rate limit (seconds).</summary>
    public double BackgroundPauseRemaining => _governor.BackgroundPauseRemaining;

    public int UnitsCharged => _governor.UnitsCharged;

    /// <summary>Follows the quota: a cooldown after "rate limit exceeded", a long wait for the budget (for the footer).</summary>
    public void SetQuotaObserver(Action<QuotaWait>? observer) => _governor.SetObserver(observer);

    /// <summary>
    /// The production handler: no cookies, no cache (API answers are never reused) and a connection timeout of 30 s, shorter than the default.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        ConnectTimeout = TimeSpan.FromSeconds(30),
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    /// <summary>An <see cref="HttpClient"/> over <see cref="CreateHandler"/> with the timeout left to the Gmail client. Keep one per process.</summary>
    public static HttpClient CreateHttpClient() => new(CreateHandler()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    // MARK: Transport

    /// <summary>Sends the call, retrying per its class. Every attempt charges its own quota.</summary>
    internal Task<byte[]> PerformAsync(Call call, CancellationToken cancellationToken) =>
        Retrying.RunAsync(_retry, call.Retry, _clock, () => AttemptAsync(call, cancellationToken), cancellationToken);

    /// <summary>One attempt; a 401 renews the token once and repeats the request inside the same attempt.</summary>
    private async Task<byte[]> AttemptAsync(Call call, CancellationToken cancellationToken)
    {
        var renewed = false;
        while (true)
        {
            await _governor.AcquireAsync(call.Cost, cancellationToken).ConfigureAwait(false);
            using var request = await MakeRequestAsync(call, "application/json", cancellationToken).ConfigureAwait(false);
            var reply = await TransportAsync(request, call.Operation, cancellationToken).ConfigureAwait(false);
            if (reply.Status == 401 && !renewed)
            {
                renewed = true;
                _tokens.InvalidateAccessToken();
                continue;
            }

            if (reply.Status is < 200 or >= 300)
            {
                throw FailFor(call.Operation, reply);
            }

            return reply.Body;
        }
    }

    /// <summary>The error of a non-2xx answer; a rate limit also puts the account on its cooldown.</summary>
    internal GmailException FailFor(string operation, HttpReply reply)
    {
        var error = GmailException.Parse(operation, reply.Status, reply.Body, reply.RetryAfter);
        if (error.Failure == Failure.RateLimited)
        {
            _governor.NoteRateLimited(operation, error.RetryAfter);
        }

        return error;
    }

    internal async Task<HttpRequestMessage> MakeRequestAsync(Call call, string accept, CancellationToken cancellationToken)
    {
        string token;
        try
        {
            token = await _tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (GmailException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            // Only the type goes into the message: an exception's text can quote the account.
            throw GmailException.FromAuth(error.GetType().Name, (error as ITransientFailure)?.IsTransient ?? false);
        }

        var host = call.Service == Service.Gmail ? _gmailHost : _peopleHost;
        if (!Uri.TryCreate(host.AbsoluteUri.TrimEnd('/') + call.PathAndQuery, UriKind.Absolute, out var url))
        {
            throw GmailException.InvalidArgument($"invalid URL for {call.Operation}");
        }

        var request = new HttpRequestMessage(new HttpMethod(call.Method), url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("Accept", accept);
        if (call.Body is { } body)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.TryAddWithoutValidation("Content-Type", call.ContentType);
        }

        return request;
    }

    /// <summary>Sends the request, raced against the request timeout; a stalled connection fails as <see cref="TransportKind.Timeout"/>.</summary>
    internal async Task<HttpReply> TransportAsync(HttpRequestMessage request, string operation, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(_requestTimeout));
        try
        {
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            return new HttpReply(
                (int)response.StatusCode,
                body,
                response.Headers.TryGetValues("Retry-After", out var retryAfter) ? retryAfter.FirstOrDefault() : null,
                response.Content.Headers.ContentType?.ToString());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Our own limit (or the HttpClient's): the caller did not cancel.
            throw GmailException.FromTransport(operation, TransportKind.Timeout, "the request timed out");
        }
        catch (HttpRequestException error)
        {
            var kind = error.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                ? TransportKind.Connect
                : TransportKind.Other;
            throw GmailException.FromTransport(operation, kind, error.HttpRequestError.ToString());
        }
    }

    // MARK: Helpers

    internal async Task<T> FetchAsync<T>(Call call, CancellationToken cancellationToken)
    {
        var data = await PerformAsync(call, cancellationToken).ConfigureAwait(false);
        return GmailJson.Deserialize<T>(data, call.Operation);
    }

    internal static string Segment(string id) => UrlEncoding.Component(id);
}
