using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>MessageDocumentTests</c>.</summary>
public sealed class MessageDocumentTests
{
    private static readonly MessageAppearance Dark = new(
        IsDark: true, TextHex: "#E6E8EE", SecondaryTextHex: "#A3AAB8", LinkHex: "#5AA2FF", RuleHex: "#3A3F4B", CodeBackgroundHex: "#1A1D24");

    private static MessageDocument Build(string? html, string text = "", MessageAppearance? appearance = null, params string[] inline) =>
        MessageDocument.Build(html, text, new HashSet<string>(inline), 2, 3, appearance ?? Dark);

    [Fact]
    public void RemovesScriptsFramesFormsHandlersAndBase()
    {
        const string hostile = """
            <html><head><title>x</title><meta http-equiv="refresh" content="0;url=https://evil.test"><base href="https://evil.test/"><link rel="stylesheet" href="https://evil.test/a.css"><script>alert(1)</script></head><body onload="steal()"><iframe src="https://evil.test"></iframe><form action="https://evil.test"><input name=a></form><a href="javascript:alert(1)">go</a><img src="https://ok.example/a.png" onerror="x()"><object data="x"></object><p>kept</p></body></html>
            """;
        var html = Build(hostile).Html;
        var forbidden = new[] { "alert(1)", "<iframe", "<form", "<input", "<base", "<link", "http-equiv", "onload", "onerror", "<object", "javascript:", "evil.test/a.css" };
        foreach (var text in forbidden)
        {
            Assert.DoesNotContain(text, html, StringComparison.Ordinal);
        }

        Assert.Contains("<p>kept</p>", html, StringComparison.Ordinal);
        Assert.Contains("go</a>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainTextIsEscapedAndLinked()
    {
        var html = Build(null, "a <b> & c\nsee https://example.com/x?y=1, ok").Html;
        Assert.Contains("a &lt;b&gt; &amp; c", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://example.com/x?y=1\">https://example.com/x?y=1</a>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void InlinePartsAreRewrittenOnlyWhenTheyExist()
    {
        var html = Build("<img src=\"cid:logo\"><img src=\"cid:gone\">", inline: "logo").Html;
        Assert.Contains(GNScheme.CidUrl(2, 3, "logo"), html, StringComparison.Ordinal);
        Assert.Contains("cid:gone", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsBlockedImagesAndTrackers()
    {
        const string source = "<img src=\"https://cdn.example.com/hero.png\"><img src=\"https://cdn.example.com/p.gif\" width=\"1\" height=\"1\">"
            + "<img src=\"https://n.list-manage.com/track/open.php?u=1\"><div style=\"background:url(https://cdn.example.com/bg.png)\"></div>";
        var document = Build(source);
        Assert.Equal(2, document.Report.RemoteImageCount);
        Assert.Equal(["cdn.example.com", "n.list-manage.com"], document.Report.BlockedTrackers.ToArray());
        Assert.True(document.Report.HasBlockedImages);
        Assert.DoesNotContain("track/open", document.Html, StringComparison.Ordinal);
        Assert.True(Build("<p>hi</p>").Report.IsEmpty);
    }

    [Fact]
    public void DocumentUses14pxWithOneAndAHalfLineHeight()
    {
        Assert.Contains("14px/1.5", Build("<p>x</p>").Html, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutTrackingProtectionTrackersCountAsOrdinaryImages()
    {
        const string source = "<img src=\"https://cdn.example.com/hero.png\"><img src=\"https://n.list-manage.com/track/open.php?u=1\">";
        var document = MessageDocument.Build(source, string.Empty, null, 1, 0, Dark, preventTracking: false);
        Assert.Equal(2, document.Report.RemoteImageCount);
        Assert.Empty(document.Report.BlockedTrackers);
        Assert.Contains("track/open", document.Html, StringComparison.Ordinal);
    }
}
