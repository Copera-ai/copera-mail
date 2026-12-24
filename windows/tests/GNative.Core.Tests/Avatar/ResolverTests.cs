using System.Text;
using GNative.Core.Avatar;

namespace GNative.Core.Tests.Avatar;

// Ported from Tests/GNAvatarTests/ResolverTests.swift.
public sealed class ResolverTests : IDisposable
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const string SvgLogo = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 8 8\"><circle cx=\"4\" cy=\"4\" r=\"3\" fill=\"#123\"/></svg>";

    private static byte[] Png(string tag) => [.. PngHeader, .. Encoding.UTF8.GetBytes(tag)];

    private readonly FakeNet _net = new();
    private readonly TempDirectory _temp = new();
    private ulong _now = 1_000_000;
    private readonly AvatarResolver _resolver;

    public ResolverTests()
    {
        _resolver = new AvatarResolver(_temp.Path, _net, _net, () => _now);
    }

    public void Dispose() => _temp.Dispose();

    private void Advance(ulong days) => _now += days * 24 * 3600;

    private static byte[] Read(AvatarImage? image)
    {
        Assert.NotNull(image);
        return File.ReadAllBytes(image.FilePath);
    }

    private static ContactPhoto[] Photo(string url) => [new ContactPhoto("Ana@Example.com", url)];

    [Fact]
    public async Task ContactPhotoBeatsOwnPhotoBeatsLogos()
    {
        _net.Http("https://photos.example/c.png", Png("contact"));
        _net.Http("https://photos.example/me.png", Png("me"));
        _net.Http("https://example.com/apple-touch-icon.png", Png("icon"));
        // Only the domain icon.
        await _resolver.RefreshSendersAsync(["ana@example.com", "me@example.com"]);
        Assert.Equal(AvatarKind.Favicon, _resolver.Avatar("ana@example.com")?.Kind);
        // The user's own profile photo is good for the account's address.
        var own = await _resolver.IngestOwnPhotoAsync("me@example.com", "https://photos.example/me.png");
        Assert.Equal(["me@example.com"], own.Addresses);
        var me = _resolver.Avatar("ME@example.com");
        Assert.Equal(AvatarKind.Contact, me?.Kind);
        Assert.Equal(Png("me"), Read(me));
        Assert.Equal(AvatarKind.Favicon, _resolver.Avatar("ana@example.com")?.Kind);
        // The contact photo beats the profile photo and the logo.
        var contact = await _resolver.IngestContactPhotosAsync([new ContactPhoto("me@example.com", "https://photos.example/c.png")]);
        Assert.Equal(["me@example.com"], contact.Addresses);
        Assert.Equal(Png("contact"), Read(_resolver.Avatar("me@example.com")));
    }

    [Fact]
    public async Task BimiBeatsFaviconAndSkipsTheIconRequest()
    {
        _net.Txt("default._bimi.example.com", "v=BIMI1; l=https://cdn.example.net/logo.svg;");
        _net.Http("https://cdn.example.net/logo.svg", SvgLogo);
        _net.Http("https://example.com/apple-touch-icon.png", Png("icon"));
        var updated = await _resolver.RefreshSendersAsync(["a@mail.example.com", "b@example.com"]);
        Assert.Equal(["a@mail.example.com", "b@example.com"], updated.Addresses);
        // The subdomain falls back to the organizational domain's record.
        Assert.Equal(3, _net.Lookups.Count);
        Assert.Contains("default._bimi.mail.example.com", _net.Lookups);
        foreach (var address in new[] { "a@mail.example.com", "b@example.com" })
        {
            var image = _resolver.Avatar(address);
            Assert.NotNull(image);
            Assert.Equal(AvatarKind.Bimi, image.Kind);
            Assert.Equal(".svg", Path.GetExtension(image.FilePath));
            Assert.Equal(Encoding.UTF8.GetBytes(SvgLogo), Read(image));
        }

        Assert.DoesNotContain(_net.Requests, request => request.Contains("apple-touch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FaviconOrderTypesAndDomainLimits()
    {
        // apple-touch-icon is missing; favicon.ico answers HTML (soft 404); the home page points at icons.
        _net.Http("https://example.com/favicon.ico", "<html>not found</html>");
        _net.Http("https://example.com/", """
            <link rel="icon" href="https://cdn.other.com/evil.png"><link rel="icon" href="//ext.other.org/e.png">
            <link rel="shortcut icon" href="/img/i.png"><link rel="icon" href="http://example.com/insecure.png">
            """);
        _net.Http("https://cdn.other.com/evil.png", Png("evil"));
        _net.Http("https://ext.other.org/e.png", Png("evil2"));
        _net.Http("https://example.com/insecure.png", Png("insecure"));
        _net.Http("https://example.com/img/i.png", Png("good"));
        await _resolver.RefreshSendersAsync(["a@example.com"]);
        var image = _resolver.Avatar("a@example.com");
        Assert.Equal(AvatarKind.Favicon, image?.Kind);
        Assert.Equal(Png("good"), Read(image));
        var requests = _net.Requests;
        Assert.Equal(["https://example.com/apple-touch-icon.png", "https://example.com/favicon.ico", "https://example.com/"], requests.Take(3));
        // Never talks to another domain nor over http.
        Assert.All(requests, request => Assert.StartsWith("https://example.com/", request, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SizeAndTypeLimits()
    {
        // BIMI: an SVG with script, one too big, and one that is not an SVG.
        _net.Txt("default._bimi.evil.com", "v=BIMI1; l=https://evil.com/a.svg");
        _net.Http("https://evil.com/a.svg", "<svg><script>x()</script></svg>");
        _net.Txt("default._bimi.big.com", "v=BIMI1; l=https://big.com/a.svg");
        _net.Http("https://big.com/a.svg", "<svg>" + new string(' ', 70 * 1024) + "</svg>");
        _net.Txt("default._bimi.html.com", "v=BIMI1; l=https://html.com/a.svg");
        _net.Http("https://html.com/a.svg", "<html></html>");
        // Icon: too big (over 256 KB) and HTML in disguise.
        _net.Http("https://huge.com/apple-touch-icon.png", [.. PngHeader, .. new byte[257 * 1024]]);
        _net.Http("https://huge.com/favicon.ico", "<!doctype html>");
        string[] all = ["a@evil.com", "a@big.com", "a@html.com", "a@huge.com"];
        var updated = await _resolver.RefreshSendersAsync(all);
        Assert.True(updated.IsEmpty, string.Join(",", updated.Addresses));
        foreach (var address in all)
        {
            Assert.Null(_resolver.Avatar(address));
        }

        // An icon just under the limit passes.
        _net.Http("https://ok.com/apple-touch-icon.png", [.. PngHeader, .. new byte[200 * 1024]]);
        Assert.Equal(["a@ok.com"], (await _resolver.RefreshSendersAsync(["a@ok.com"])).Addresses);
    }

    [Fact]
    public async Task GenericDomainsNeverUseDomainIconsButKeepContactPhotos()
    {
        _net.Http("https://gmail.com/apple-touch-icon.png", Png("g"));
        _net.Http("https://photos.example/p.png", Png("person"));
        string[] all = ["bob@gmail.com", "x@outlook.com", "y@yahoo.co.uk", "z@hotmail.fr", "w@icloud.com"];
        Assert.True((await _resolver.RefreshSendersAsync(all)).IsEmpty);
        Assert.True(_net.Silent, string.Join(" ", _net.Requests.Concat(_net.Lookups)));
        Assert.All(all, address => Assert.Null(_resolver.Avatar(address)));
        // A contact photo of a Gmail address still counts.
        await _resolver.IngestContactPhotosAsync([new ContactPhoto("bob@gmail.com", "https://photos.example/p.png")]);
        Assert.Equal(AvatarKind.Contact, _resolver.Avatar("bob@gmail.com")?.Kind);
    }

    [Fact]
    public async Task OptionOffHidesLogosAndStopsFetching()
    {
        _net.Http("https://example.com/apple-touch-icon.png", Png("icon"));
        _net.Http("https://photos.example/p.png", Png("person"));
        await _resolver.RefreshSendersAsync(["a@example.com"]);
        Assert.NotNull(_resolver.Avatar("a@example.com"));
        Assert.True(_resolver.ShowSenderLogos);

        _resolver.ShowSenderLogos = false;
        _net.ClearLogs();
        Assert.Null(_resolver.Avatar("a@example.com"));
        Assert.True((await _resolver.RefreshSendersAsync(["b@other.com"])).IsEmpty);
        Assert.True(_net.Silent);
        // The contact photo goes on.
        await _resolver.IngestContactPhotosAsync([new ContactPhoto("a@example.com", "https://photos.example/p.png")]);
        Assert.Equal(AvatarKind.Contact, _resolver.Avatar("a@example.com")?.Kind);
        // Back on, the cached logo returns without network.
        _resolver.ShowSenderLogos = true;
        Assert.NotNull(_resolver.Avatar("b@example.com"));
    }

    [Fact]
    public async Task AvatarLookupNeverTouchesTheNetwork()
    {
        _net.Http("https://example.com/apple-touch-icon.png", Png("icon"));
        Assert.Null(_resolver.Avatar("a@example.com"));
        Assert.True(_net.Silent, "reading a message must not generate traffic");
        await _resolver.RefreshSendersAsync(["a@example.com"]);
        _net.ClearLogs();
        for (var i = 0; i < 3; i++)
        {
            Assert.NotNull(_resolver.Avatar("a@example.com"));
            Assert.Null(_resolver.Avatar("unknown@nowhere.org"));
            Assert.Null(_resolver.Avatar("not an address"));
        }

        Assert.True(_net.Silent);
    }

    [Fact]
    public async Task CacheTtlHitsSevenDaysMissesOneDay()
    {
        _net.Http("https://hit.com/apple-touch-icon.png", Png("v1"));
        string[] both = ["a@hit.com", "a@miss.com"];
        Assert.Equal(["a@hit.com"], (await _resolver.RefreshSendersAsync(both)).Addresses);
        Assert.NotEmpty(_net.Requests);
        // Right after: all cached, no request, nothing updated.
        _net.ClearLogs();
        Assert.True((await _resolver.RefreshSendersAsync(both)).IsEmpty);
        Assert.True(_net.Silent);
        // After 1 day only the miss is tried again.
        Advance(1);
        _net.Http("https://miss.com/favicon.ico", [0, 0, 1, 0, 1, 0, 1, (byte)'x']);
        var afterDay = await _resolver.RefreshSendersAsync(both);
        Assert.Equal(["a@miss.com"], afterDay.Addresses);
        Assert.All(_net.Requests, request => Assert.Contains("miss.com", request, StringComparison.Ordinal));
        // After 7 days the hit is fetched again; with the same content nobody is told.
        Advance(7);
        _net.ClearLogs();
        var sameContent = await _resolver.RefreshSendersAsync(both);
        Assert.True(sameContent.IsEmpty, string.Join(",", sameContent.Addresses));
        Assert.Contains(_net.Requests, request => request.Contains("hit.com", StringComparison.Ordinal));
        // New content: tells.
        _net.Http("https://hit.com/apple-touch-icon.png", Png("v2"));
        Advance(8);
        var changed = await _resolver.RefreshSendersAsync(both);
        Assert.Contains("a@hit.com", changed.Addresses);
        Assert.Equal(Png("v2"), Read(_resolver.Avatar("a@hit.com")));
    }

    [Fact]
    public async Task FailedRefreshKeepsTheStaleImageAndDoesNotInsist()
    {
        _net.Http("https://example.com/apple-touch-icon.png", Png("v1"));
        await _resolver.RefreshSendersAsync(["a@example.com"]);
        Advance(8);
        _net.ClearHttp();
        Assert.True((await _resolver.RefreshSendersAsync(["a@example.com"])).IsEmpty);
        Assert.Equal(Png("v1"), Read(_resolver.Avatar("a@example.com")));
        _net.ClearLogs();
        await _resolver.RefreshSendersAsync(["a@example.com"]);
        Assert.True(_net.Silent, "the failure is cached");
    }

    [Fact]
    public async Task ContactPhotosRefetchOnlyWhenUrlChangesOrExpires()
    {
        _net.Http("https://photos.example/1.png", Png("one"));
        _net.Http("https://photos.example/2.png", Png("two"));
        Assert.Equal(["ana@example.com"], (await _resolver.IngestContactPhotosAsync(Photo("https://photos.example/1.png"))).Addresses);
        _net.ClearLogs();
        Assert.True((await _resolver.IngestContactPhotosAsync(Photo("https://photos.example/1.png"))).IsEmpty);
        Assert.True(_net.Silent);
        var changed = await _resolver.IngestContactPhotosAsync(Photo("https://photos.example/2.png"));
        Assert.Equal(["ana@example.com"], changed.Addresses);
        Assert.Equal(Png("two"), Read(_resolver.Avatar("ana@example.com")));
        // A download failure does not erase the photo and is not redone the same day.
        Advance(8);
        _net.ClearHttp();
        Assert.True((await _resolver.IngestContactPhotosAsync(Photo("https://photos.example/2.png"))).IsEmpty);
        Assert.Equal(Png("two"), Read(_resolver.Avatar("ana@example.com")));
        _net.ClearLogs();
        await _resolver.IngestContactPhotosAsync(Photo("https://photos.example/2.png"));
        Assert.True(_net.Silent);
        // A non-image, junk URLs and junk addresses are refused.
        _net.Http("https://photos.example/html", "<html>");
        (string Address, string Url)[] cases =
        [
            ("b@example.com", "https://photos.example/html"), ("c@example.com", "not a url"), ("not-an-address", "https://photos.example/1.png"),
        ];
        foreach (var (address, url) in cases)
        {
            var updated = await _resolver.IngestContactPhotosAsync([new ContactPhoto(address, url)]);
            Assert.True(updated.IsEmpty, address);
            Assert.Null(_resolver.Avatar(address));
        }
    }

    [Fact]
    public async Task TheSharedDomainIsFetchedOnce()
    {
        _net.Http("https://example.com/apple-touch-icon.png", Png("icon"));
        var many = Enumerable.Range(0, 20).Select(i => "user" + i + "@example.com").ToList();
        var updated = await _resolver.RefreshSendersAsync(many);
        Assert.Equal(20, updated.Addresses.Count);
        Assert.Equal(["https://example.com/apple-touch-icon.png"], _net.Requests);
        Assert.Equal(["default._bimi.example.com"], _net.Lookups);
    }

    [Fact]
    public async Task CancellationStopsARefresh()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _resolver.RefreshSendersAsync(["a@example.com"], cancel.Token));
    }

    /// <summary>Counts how many downloads run at the same time.</summary>
    private sealed class SlowNet : IAvatarFetching
    {
        private readonly object _gate = new();
        private int _inflight;

        public int Peak { get; private set; }

        public async Task<Fetched> GetAsync(Uri url, int maxBytes, FetchScope scope, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _inflight++;
                Peak = Math.Max(Peak, _inflight);
            }

            await Task.Delay(20, cancellationToken);
            lock (_gate)
            {
                _inflight--;
            }

            return url.AbsolutePath == "/apple-touch-icon.png" ? new Fetched(Png("x"), null, url) : throw new FetchException(FetchError.Status);
        }
    }

    [Fact]
    public async Task AtMostFourDownloadsRunAtOnce()
    {
        using var temp = new TempDirectory();
        var net = new SlowNet();
        var resolver = new AvatarResolver(temp.Path, new FakeNet(), net);
        var many = Enumerable.Range(0, 40).Select(i => "a@site" + i + ".test").ToList();
        var updated = await resolver.RefreshSendersAsync(many);
        Assert.Equal(40, updated.Addresses.Count);
        Assert.InRange(net.Peak, 2, 4);
    }
}
