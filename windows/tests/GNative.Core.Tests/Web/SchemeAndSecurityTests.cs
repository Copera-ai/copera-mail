using System.Text;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>SchemeAndSecurityTests</c> (x-gn scheme and security headers).</summary>
public sealed class SchemeAndSecurityTests
{
    [Fact]
    public void RoutesRoundTrip()
    {
        Assert.Equal(new MessageRoute(3, 7), GNScheme.Parse(GNScheme.MessageUrl(3, 7, 2)));
        var cid = GNScheme.CidUrl(1, 0, "logo@x.example");
        Assert.Equal(new CidRoute(1, 0, "logo@x.example"), GNScheme.Parse(cid));
        Assert.Equal(new ThreadRoute(9), GNScheme.Parse("x-gn://app/t/9"));
        Assert.Equal(new ThreadRoute(9), GNScheme.Parse("X-GN://APP/t/9"));
    }

    [Fact]
    public void ContentIdsWithSpecialCharactersSurvive()
    {
        const string id = "a b/c?d#e%f<g>";
        var url = GNScheme.CidUrl(1, 2, id);
        Assert.DoesNotContain(' ', url[10..]);
        Assert.Equal(new CidRoute(1, 2, id), GNScheme.Parse(url));
    }

    [Fact]
    public void ForeignOrMalformedUrlsAreNotRoutes()
    {
        var urls = new[]
        {
            "x-gn://other/t/1", "x-gn://app", "x-gn://app/", "x-gn://app/t", "x-gn://app/t/x", "x-gn://app/t/-1", "x-gn://app/t/1/m",
            "x-gn://app/t/1/m/a", "x-gn://app/t/1/c/0/", "x-gn://appx/t/1", "https://app/t/1", "x-gn:/app/t/1", "x-gn://app/t/1/m/0/extra",
            "x-gn://app/t/99999999999",
        };
        foreach (var url in urls)
        {
            Assert.Null(GNScheme.Parse(url));
        }
    }

    [Fact]
    public void MessageCspForbidsEveryFormOfScriptAndEmbedding()
    {
        foreach (var remote in new[] { RemoteContent.Blocked, RemoteContent.ImagesAllowed })
        {
            var csp = ContentSecurity.MessageCsp(remote);
            Assert.Equal(["'none'"], ContentSecurity.Directive("default-src", csp));
            var denied = new[] { "script-src", "object-src", "frame-src", "child-src", "connect-src", "media-src", "worker-src", "manifest-src", "form-action", "base-uri" };
            foreach (var name in denied)
            {
                Assert.Equal(["'none'"], ContentSecurity.Directive(name, csp));
            }

            Assert.DoesNotContain("unsafe-eval", csp, StringComparison.Ordinal);

            // 'unsafe-inline' is only for styles.
            foreach (var part in csp.Split(';').Where(part => part.Contains("'unsafe-inline'", StringComparison.Ordinal)))
            {
                Assert.StartsWith("style-src", part.Trim(), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void ImagesAreLocalUnlessRemoteIsAllowed()
    {
        var blocked = ContentSecurity.MessageCsp(RemoteContent.Blocked);
        Assert.Equal(["x-gn:", "data:"], ContentSecurity.Directive("img-src", blocked));
        Assert.DoesNotContain("http", blocked, StringComparison.Ordinal);
        var allowed = ContentSecurity.MessageCsp(RemoteContent.ImagesAllowed);
        Assert.Equal(["x-gn:", "data:", "https:", "http:"], ContentSecurity.Directive("img-src", allowed));

        // Allowing images does not free fonts, styles, media or connections.
        Assert.Equal(["data:"], ContentSecurity.Directive("font-src", allowed));
        Assert.Equal(["'none'"], ContentSecurity.Directive("connect-src", allowed));
    }

    [Fact]
    public void ResourceCspSandboxesEverything()
    {
        var csp = ContentSecurity.ResourceCsp;
        Assert.Equal(["'none'"], ContentSecurity.Directive("default-src", csp));
        Assert.Contains("sandbox", csp, StringComparison.Ordinal);
        Assert.Null(ContentSecurity.Directive("script-src", csp));
    }

    [Fact]
    public void CommonHeadersHardenEveryResponse()
    {
        var headers = ContentSecurity.CommonHeaders();
        Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
        Assert.Equal("no-referrer", headers["Referrer-Policy"]);
        Assert.Equal("no-store", headers["Cache-Control"]);
    }

    // MARK: Responder

    private static ServedMessage Served(RemoteContent remote = RemoteContent.Blocked)
    {
        var document = new MessageDocument("<p>hello</p>", new RemoteContentReport());
        var logo = new InlineResource(new byte[] { 1, 2, 3 }, "image/png");
        return new ServedMessage(4, 1, document, new Dictionary<string, InlineResource> { ["logo"] = logo }, remote);
    }

    [Fact]
    public void ServesTheDocumentWithItsCsp()
    {
        var answer = MessageResponder.Respond(GNScheme.MessageUrl(4, 1), Served(RemoteContent.ImagesAllowed));
        Assert.Equal(200, answer.Status);
        Assert.Equal("text/html; charset=utf-8", answer.Headers["Content-Type"]);
        Assert.Equal(ContentSecurity.MessageCsp(RemoteContent.ImagesAllowed), answer.Headers["Content-Security-Policy"]);
        Assert.Equal("<p>hello</p>", Encoding.UTF8.GetString(answer.Body.Span));
    }

    [Fact]
    public void ResolvesCidToTheInlinePartWithASandbox()
    {
        var answer = MessageResponder.Respond(GNScheme.CidUrl(4, 1, "logo"), Served());
        Assert.Equal(200, answer.Status);
        Assert.Equal("image/png", answer.Headers["Content-Type"]);
        Assert.Equal(ContentSecurity.ResourceCsp, answer.Headers["Content-Security-Policy"]);
        Assert.Equal(new byte[] { 1, 2, 3 }, answer.Body.ToArray());
        using var stream = answer.OpenBody();
        Assert.Equal(3, stream.Length);
    }

    [Fact]
    public void OtherGenerationsMessagesAndUnknownPartsAre404()
    {
        var urls = new[]
        {
            GNScheme.MessageUrl(5, 1), GNScheme.MessageUrl(4, 2), GNScheme.CidUrl(4, 1, "nope"), GNScheme.CidUrl(3, 1, "logo"),
            "https://example.com/", "x-gn://app/r/thread.css",
        };
        foreach (var url in urls)
        {
            Assert.Equal(404, MessageResponder.Respond(url, Served()).Status);
        }

        Assert.Equal(404, MessageResponder.Respond(GNScheme.MessageUrl(4, 1), null).Status);
    }
}
