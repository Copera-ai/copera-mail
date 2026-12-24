using System.Text;
using GNative.Core.Avatar;

namespace GNative.Core.Tests.Avatar;

// Ported from Tests/GNAvatarTests/AvatarUnitTests.swift (BIMIAndFaviconTests).
public class BimiAndFaviconTests
{
    private static string? Parse(string txt) => Bimi.ParseRecord(txt)?.AbsoluteUri;

    [Fact]
    public void Records()
    {
        Assert.Equal("https://cdn.example.com/logo.svg", Parse("v=BIMI1; l=https://cdn.example.com/logo.svg; a=https://x/y.pem"));
        Assert.Equal("https://e.com/a.svg", Parse("V=bimi1;L=https://e.com/a.svg"));
        Assert.Null(Parse("v=BIMI1; l="));
        Assert.Null(Parse("v=BIMI1; l=http://e.com/a.svg"));
        Assert.Null(Parse("v=BIMI1; l=file:///etc/passwd"));
        Assert.Null(Parse("v=spf1 -all"));
        Assert.Null(Parse("l=https://e.com/a.svg"));
        Assert.NotNull(Bimi.FindLogoUrl(["v=spf1 -all", "v=BIMI1;l=https://e.com/a.svg"]));
    }

    private static bool Valid(string svg) => Bimi.ValidateSvg(Encoding.UTF8.GetBytes(svg));

    [Fact]
    public void SvgValidation()
    {
        var good = "<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><title>x</title>"
            + "<circle cx=\"5\" cy=\"5\" r=\"4\" fill=\"#fff\"/><path id=\"p\" d=\"M0 0\"/></svg>";
        Assert.True(Valid(good));
        Assert.True(Valid("<svg viewBox=\"0 0 1 1\"><use href=\"#p\"/></svg>"));
        string[] bad =
        [
            "<svg><script>alert(1)</script></svg>", "<svg onload=\"x()\"></svg>", "<svg><foreignObject/></svg>",
            "<svg><image href=\"data:image/png;base64,AA\"/></svg>", "<svg><use xlink:href=\"https://evil/x.svg#a\"/></svg>",
            "<svg><a href=\"#x\"><rect/></a></svg>", "<svg><set attributeName=\"x\"/></svg>",
            "<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg/>", "<svg style=\"fill:url(http://x/y)\"/>",
            "<html><body><svg/></body></html>", "PNG not svg", string.Empty,
        ];
        foreach (var svg in bad)
        {
            Assert.False(Valid(svg), svg);
        }

        Assert.False(Valid("<svg>" + new string(' ', Bimi.MaxSvgBytes)));
        // Bytes that are not UTF-8 are refused, and a leading byte order mark is tolerated.
        Assert.False(Bimi.ValidateSvg([0x3C, 0x73, 0x76, 0x67, 0xFF, 0xFE, 0x3E]));
        Assert.True(Valid("\uFEFF  <svg/>"));
    }

    [Fact]
    public void FindsIconsWithTouchFirst()
    {
        const string html = """
            <!doctype html><head><LINK REL="shortcut icon" HREF='/f.ico'>
            <link rel=stylesheet href=/a.css><link href="/touch.png" rel="apple-touch-icon" sizes="180x180"/>
            <link rel="mask-icon" href="/m.svg"><link rel="icon" type="image/png" href=https://cdn.x.com/i.png>
            <linkfoo rel="icon" href="/no"><link rel="icon"></head>
            """;
        Assert.Equal(["/touch.png", "/f.ico", "https://cdn.x.com/i.png"], Favicon.IconLinks(html));
        Assert.Empty(Favicon.IconLinks("<p>no links</p>"));
        Assert.Empty(Favicon.IconLinks("<link rel=icon href=/x"));
    }
}
