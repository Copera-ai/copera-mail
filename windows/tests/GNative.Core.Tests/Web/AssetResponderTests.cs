using System.Text;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Tests of the <c>x-gn://app/r/&lt;name&gt;</c> asset mapping (no Swift original: the Mac app serves no assets from the scheme yet).</summary>
public sealed class AssetResponderTests
{
    private static readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal)
    {
        ["composer.html"] = Encoding.UTF8.GetBytes("<p>composer</p>"),
        ["editor.js"] = Encoding.UTF8.GetBytes("var x = 1;"),
        ["a b.css"] = Encoding.UTF8.GetBytes("p{}"),
        ["secret"] = [1],
    };

    private static byte[]? Lookup(string name) => Files.GetValueOrDefault(name);

    private static MessageResponse Respond(string url) => AssetResponder.Respond(url, Lookup, "default-src 'none'");

    [Fact]
    public void ServesAKnownFileWithItsMimeTypeAndSecurityHeaders()
    {
        var page = Respond(GNScheme.AssetUrl("composer.html"));
        Assert.Equal(200, page.Status);
        Assert.Equal("text/html; charset=utf-8", page.Headers["Content-Type"]);
        Assert.Equal("default-src 'none'", page.Headers["Content-Security-Policy"]);
        Assert.Equal("nosniff", page.Headers["X-Content-Type-Options"]);
        Assert.Equal("<p>composer</p>", AssetResponder.Text(page));
        Assert.Equal("text/javascript; charset=utf-8", Respond("x-gn://app/r/editor.js").Headers["Content-Type"]);
    }

    [Fact]
    public void DecodesPercentEscapesInTheName()
    {
        Assert.Equal("x-gn://app/r/a%20b.css", GNScheme.AssetUrl("a b.css"));
        Assert.Equal(200, Respond("x-gn://app/r/a%20b.css").Status);
    }

    [Fact]
    public void UnknownTypesAndUnsafeNamesAre404()
    {
        Assert.Equal(404, Respond("x-gn://app/r/secret").Status);
        Assert.Equal(404, Respond("x-gn://app/r/missing.js").Status);
        Assert.Equal(404, Respond("x-gn://app/r/..%2Feditor.js").Status);
        Assert.Equal(404, Respond("x-gn://app/r/.hidden.js").Status);
        Assert.Equal(404, Respond("x-gn://app/r/c%3A%5Cx.js").Status);
        Assert.Equal(404, Respond("x-gn://app/t/1/m/0").Status);
        Assert.Equal(404, Respond("https://example.com/editor.js").Status);
    }

    [Fact]
    public void SafeNamesAreSingleSegments()
    {
        Assert.True(AssetResponder.IsSafeName("editor.js"));
        Assert.False(AssetResponder.IsSafeName("a/b.js"));
        Assert.False(AssetResponder.IsSafeName("a\\b.js"));
        Assert.False(AssetResponder.IsSafeName(".x.js"));
        Assert.False(AssetResponder.IsSafeName(string.Empty));
        Assert.Null(AssetResponder.MimeType("noextension"));
        Assert.Equal("image/svg+xml", AssetResponder.MimeType("logo.SVG"));
    }
}
