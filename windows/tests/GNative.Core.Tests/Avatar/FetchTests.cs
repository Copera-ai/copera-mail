using System.Net;
using GNative.Core.Avatar;

namespace GNative.Core.Tests.Avatar;

// Ported from Tests/GNAvatarTests/FetchTests.swift (URLProtocol stub becomes an HttpMessageHandler stub).
public class FetchTests
{
    private static HttpClientFetcher Fetcher(Func<Uri, StubReply> route, TimeSpan? timeout = null) =>
        new(new HttpClient(new StubHandler(route)), timeout ?? TimeSpan.FromSeconds(3), allowInsecure: true,
            (_, _) => Task.FromResult<IReadOnlyList<IPAddress>>([]));

    private static Uri Url(string host, string path) => new("http://" + host + path);

    private static async Task<FetchError> ErrorOf(Task<Fetched> call) => (await Assert.ThrowsAsync<FetchException>(() => call)).Error;

    [Fact]
    public async Task ReturnsBodyAndEnforcesSizeAndStatus()
    {
        var fetcher = Fetcher(url => url.AbsolutePath switch
        {
            "/ok" => new StubReply(200, new byte[100]),
            "/big" => new StubReply(200, new byte[2000]),
            "/bigStreamed" => new StubReply(200, new byte[2000], Streamed: true),
            _ => new StubReply(404),
        });
        const string host = "size.localhost";
        var got = await fetcher.GetAsync(Url(host, "/ok"), 100, FetchScope.AnyHttps);
        Assert.Equal(100, got.Body.Length);
        Assert.Equal(FetchError.TooLarge, await ErrorOf(fetcher.GetAsync(Url(host, "/big"), 1000, FetchScope.AnyHttps)));
        // No Content-Length: the limit still holds while reading.
        Assert.Equal(FetchError.TooLarge, await ErrorOf(fetcher.GetAsync(Url(host, "/bigStreamed"), 1000, FetchScope.AnyHttps)));
        Assert.Equal(FetchError.Status, await ErrorOf(fetcher.GetAsync(Url(host, "/missing"), 1000, FetchScope.AnyHttps)));
    }

    [Fact]
    public async Task RedirectsStayInScopeAndAreBounded()
    {
        var fetcher = Fetcher(url => url.AbsolutePath switch
        {
            "/a" => new StubReply(302, Headers: new Dictionary<string, string> { ["Location"] = "/b" }),
            "/b" => new StubReply(200, [7, 7, 7, 7]),
            "/out" => new StubReply(302, Headers: new Dictionary<string, string> { ["Location"] = "http://127.0.0.1/" }),
            "/loop" => new StubReply(302, Headers: new Dictionary<string, string> { ["Location"] = "/loop" }),
            "/nowhere" => new StubReply(302),
            _ => new StubReply(404),
        });
        const string host = "redirect.localhost";
        var scope = FetchScope.SameOrg("localhost");
        var got = await fetcher.GetAsync(Url(host, "/a"), 100, scope);
        Assert.Equal("/b", got.FinalUrl.AbsolutePath);
        // Out of the domain (127.0.0.1 is not localhost): refused.
        Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(fetcher.GetAsync(Url(host, "/out"), 100, scope)));
        Assert.Equal(FetchError.Redirect, await ErrorOf(fetcher.GetAsync(Url(host, "/loop"), 100, scope)));
        Assert.Equal(FetchError.Redirect, await ErrorOf(fetcher.GetAsync(Url(host, "/nowhere"), 100, scope)));
    }

    [Fact]
    public async Task TimesOut()
    {
        var fetcher = Fetcher(_ => new StubReply(null), TimeSpan.FromMilliseconds(100));
        Assert.Equal(FetchError.Timeout, await ErrorOf(fetcher.GetAsync(Url("slow.localhost", "/"), 100, FetchScope.AnyHttps)));
    }

    [Fact]
    public async Task CallerCancellationIsNotATimeout()
    {
        var fetcher = Fetcher(_ => new StubReply(null), TimeSpan.FromSeconds(30));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetcher.GetAsync(Url("slow.localhost", "/"), 100, FetchScope.AnyHttps, cancel.Token));
    }

    [Fact]
    public async Task TransportFailureIsANetworkError()
    {
        using var client = new HttpClient(new FailingHandler());
        var fetcher = new HttpClientFetcher(client, TimeSpan.FromSeconds(3), allowInsecure: true, (_, _) => Task.FromResult<IReadOnlyList<IPAddress>>([]));
        Assert.Equal(FetchError.Network, await ErrorOf(fetcher.GetAsync(Url("down.localhost", "/"), 100, FetchScope.AnyHttps)));
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }

    [Fact]
    public async Task ProductionFetcherRefusesHttpIpLiteralsAndForeignHosts()
    {
        // None of this opens a connection: every refusal happens before the request.
        using var client = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("no request may be sent")));
        var fetcher = new HttpClientFetcher(client);
        Task<Fetched> Call(string url, FetchScope scope) => fetcher.GetAsync(new Uri(url), 10, scope);
        Assert.Equal(FetchError.Insecure, await ErrorOf(Call("http://example.com/x.png", FetchScope.AnyHttps)));
        Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(Call("https://127.0.0.1/x.png", FetchScope.AnyHttps)));
        Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(Call("https://[::1]/x.png", FetchScope.AnyHttps)));
        // Other spellings of the local address are literals too.
        Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(Call("https://2130706433/x.png", FetchScope.AnyHttps)));
        Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(Call("https://0x7f.1/x.png", FetchScope.AnyHttps)));
        var scope = FetchScope.SameOrg("example.com");
        Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(Call("https://evil.org/x.png", scope)));
        Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(Call("https://example.com.evil.org/x.png", scope)));
    }

    [Fact]
    public async Task ProductionFetcherRefusesANameThatResolvesToAPrivateAddress()
    {
        using var client = new HttpClient(new StubHandler(_ => throw new InvalidOperationException("no request may be sent")));
        Task<IReadOnlyList<IPAddress>> Resolve(string host, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(host switch
            {
                "lan.example" => [IPAddress.Parse("192.168.1.20")],
                "mixed.example" => [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.0.0.1")],
                _ => [],
            });
        var fetcher = new HttpClientFetcher(client, TimeSpan.FromSeconds(3), allowInsecure: false, Resolve);
        foreach (var host in new[] { "lan.example", "mixed.example", "nothing.example" })
        {
            Assert.Equal(FetchError.HostNotAllowed, await ErrorOf(fetcher.GetAsync(new Uri("https://" + host + "/x.png"), 10, FetchScope.AnyHttps)));
        }
    }

    [Fact]
    public async Task ProductionClientNeverConnectsToANonPublicAddress()
    {
        // The connect-time check refuses before any socket is opened, whatever the name resolves to ("localhost" is this machine).
        using var client = HttpClientFetcher.CreateClient();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync(new Uri("https://localhost:9/")));
    }
}
