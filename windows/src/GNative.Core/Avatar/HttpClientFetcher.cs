using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace GNative.Core.Avatar;

/// <summary>
/// The real client, on an injected <see cref="HttpClient"/>: https only, short deadline, size limit, redirects followed by hand
/// (inside the scope) and no local network address. The client must not follow redirects or keep cookies:
/// <see cref="CreateClient"/> builds one that is also pinned to public addresses at connect time.
/// </summary>
public sealed class HttpClientFetcher : IAvatarFetching
{
    /// <summary>Total deadline of each download.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private const int MaxRedirects = 3;

    private readonly HttpClient _client;
    private readonly TimeSpan _timeout;
    private readonly bool _allowInsecure;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _resolve;

    /// <summary>Production fetcher over <paramref name="client"/> (build it with <see cref="CreateClient"/>).</summary>
    public HttpClientFetcher(HttpClient client, TimeSpan? timeout = null)
        : this(client, timeout ?? DefaultTimeout, allowInsecure: false, IPAddressCheck.SystemResolveAsync)
    {
    }

    /// <summary>For tests: <paramref name="allowInsecure"/> accepts <c>http</c> and skips the local address checks.</summary>
    internal HttpClientFetcher(
        HttpClient client, TimeSpan timeout, bool allowInsecure, Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve)
    {
        _client = client;
        _timeout = timeout;
        _allowInsecure = allowInsecure;
        _resolve = resolve;
    }

    /// <summary>
    /// A client with no cookies, no automatic redirects, no proxy and no credentials, whose connections only ever go to public
    /// addresses (the check runs on the addresses it is about to connect to, so a name that changes its answer cannot slip by).
    /// </summary>
    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectToPublicAddressAsync,
        };
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(10) };
        // The Mac sends the bare "Copera Mail"; a product token cannot contain a space, so the header is written as is.
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Copera Mail");
        return client;
    }

    private static async ValueTask<Stream> ConnectToPublicAddressAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await IPAddressCheck.SystemResolveAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Count == 0 || !addresses.All(IPAddressCheck.IsPublic))
        {
            throw new HttpRequestException("Connection to a non-public address refused.");
        }

        SocketException? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException error)
            {
                socket.Dispose();
                last = error;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException("Could not connect.", last);
    }

    public async Task<Fetched> GetAsync(Uri url, int maxBytes, FetchScope scope, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        try
        {
            return await RunAsync(url, maxBytes, scope, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FetchException(FetchError.Timeout);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or SocketException)
        {
            throw new FetchException(FetchError.Network);
        }
    }

    private async Task CheckAsync(Uri url, FetchScope scope, CancellationToken cancellationToken)
    {
        var secure = url.Scheme == Uri.UriSchemeHttps;
        if (!(secure || (_allowInsecure && url.Scheme == Uri.UriSchemeHttp)))
        {
            throw new FetchException(FetchError.Insecure);
        }

        var host = url.Host;
        if (host.Length == 0)
        {
            throw new FetchException(FetchError.HostNotAllowed);
        }

        // No IP literals (any spelling): a name must resolve only to public addresses (a malicious sender cannot aim its domain at
        // the user's LAN).
        if (!_allowInsecure && (url.HostNameType != UriHostNameType.Dns || IPAddressCheck.ParseLiteral(host) is not null))
        {
            throw new FetchException(FetchError.HostNotAllowed);
        }

        if (!scope.Allows(host))
        {
            throw new FetchException(FetchError.HostNotAllowed);
        }

        if (!_allowInsecure && !await IPAddressCheck.ResolvesOnlyToPublicAddressesAsync(host, _resolve, cancellationToken).ConfigureAwait(false))
        {
            throw new FetchException(FetchError.HostNotAllowed);
        }
    }

    private async Task<Fetched> RunAsync(Uri start, int maxBytes, FetchScope scope, CancellationToken cancellationToken)
    {
        var url = start;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            await CheckAsync(url, scope, cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(url, location, out var next))
                {
                    throw new FetchException(FetchError.Redirect);
                }

                url = next;
                continue;
            }

            if (status != 200)
            {
                throw new FetchException(FetchError.Status);
            }

            if (response.Content.Headers.ContentLength > maxBytes)
            {
                throw new FetchException(FetchError.TooLarge);
            }

            var body = await ReadLimitedAsync(response.Content, maxBytes, cancellationToken).ConfigureAwait(false);
            return new Fetched(body, response.Content.Headers.ContentType?.ToString(), url);
        }

        throw new FetchException(FetchError.Redirect);
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes)
            {
                throw new FetchException(FetchError.TooLarge);
            }
        }
    }
}
