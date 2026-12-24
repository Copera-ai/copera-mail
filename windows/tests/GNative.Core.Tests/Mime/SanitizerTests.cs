using System.Diagnostics;
using System.Text;
using GNative.Core.Mime;

namespace GNative.Core.Tests.Mime;

public class SanitizerTests
{
    private static string Clean(string html) => QuotedHtmlSanitizer.Sanitize(html);

    [Fact]
    public void OrdinaryEmailHtmlIsKept()
    {
        var html = "<div dir=\"ltr\">Hi <b>Ana</b>,<br>see <a href=\"https://example.com/x?a=1&amp;b=2\">the link</a> and "
            + "<a href=\"mailto:ana@example.org\">mail me</a>.</div>";
        Assert.Equal(html, Clean(html));
    }

    [Fact]
    public void StylesClassesAndDataAttributesSurvive()
    {
        const string Html = "<div class=\"gmail_quote\" data-smartmail=\"gmail_signature\" style=\"color:red;font-weight:bold\">x</div>";
        Assert.Equal(Html, Clean(Html));
    }

    [Fact]
    public void TablesKeepTheirLayoutAttributes()
    {
        const string Html = "<table width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" bgcolor=\"#ffffff\">"
            + "<tbody><tr><td align=\"center\" style=\"padding:0 10px\">x</td></tr></tbody></table>";
        Assert.Equal(Html, Clean(Html));
    }

    [Fact]
    public void FontTagsAreKept()
    {
        const string Html = "<font color=\"#ff0000\" face=\"Arial\" size=\"2\">red</font>";
        Assert.Equal(Html, Clean(Html));
    }

    [Fact]
    public void DocumentShellHeadAndScriptsDisappear()
    {
        const string Html = "<!DOCTYPE html><html><head><title>t</title><style>p{color:red}</style><meta charset=utf-8></head>"
            + "<body class=\"x\"><!--[if mso]><v:rect/><![endif]--><p>Hello</p><script>evil()</script></body></html>";
        Assert.Equal("<p>Hello</p>", Clean(Html));
    }

    [Fact]
    public void EventHandlersAreRemoved()
    {
        Assert.Equal("<img src=\"https://example.com/a.png\">", Clean("<img src=\"https://example.com/a.png\" onerror=\"alert(1)\">"));
        Assert.Equal("<a href=\"https://example.com\">go</a>", Clean("<a href=\"https://example.com\" onclick=\"x()\" onmouseover=y()>go</a>"));
        Assert.Equal("<details>d</details>", Clean("<details ontoggle=\"alert(1)\">d</details>"));
    }

    [Fact]
    public void DangerousUrlSchemesAreRemoved()
    {
        Assert.Equal("<a>x</a>", Clean("<a href=\"javascript:alert(1)\">x</a>"));
        Assert.Equal("<a>x</a>", Clean("<a href=\" JaVaScRiPt:alert(1)\">x</a>"));
        Assert.Equal("<a>x</a>", Clean("<a href=\"vbscript:x\">x</a>"));
        Assert.Equal("<a>x</a>", Clean("<a href=\"data:text/html;base64,PHNjcmlwdD4=\">x</a>"));
        Assert.Equal("<img>", Clean("<img src=\"javascript:alert(1)\">"));
    }

    [Fact]
    public void RelativeAndProtocolRelativeUrlsAreRemoved()
    {
        Assert.Equal("<a>x</a>", Clean("<a href=\"//evil.example/x\">x</a>"));
        Assert.Equal("<a>x</a>", Clean("<a href=\"/path\">x</a>"));
        Assert.Equal("<img>", Clean("<img src=\"logo.png\">"));
    }

    [Fact]
    public void CidAndRasterDataImagesAreKept()
    {
        Assert.Equal("<img src=\"cid:logo@example.org\" width=\"10\">", Clean("<img src=\"cid:logo@example.org\" width=\"10\">"));
        const string Png = "<img src=\"data:image/png;base64,iVBORw0KGgo=\" alt=\"x\">";
        Assert.Equal(Png, Clean(Png));
    }

    [Fact]
    public void SvgDataImagesAndDataInLinksAreRemoved()
    {
        Assert.Equal("<img>", Clean("<img src=\"data:image/svg+xml;base64,PHN2Zz4=\">"));
        Assert.Equal("<img>", Clean("<img src=\"data:text/html,<script>alert(1)</script>\">"));
    }

    [Theory]
    [InlineData("<svg onload=\"alert(1)\"><script>alert(1)</script></svg>")]
    [InlineData("<iframe src=\"https://evil.example\">fallback text</iframe>")]
    [InlineData("<object data=\"x.swf\">fallback text</object>")]
    [InlineData("<embed src=\"x.swf\">")]
    [InlineData("<math><mi xlink:href=\"javascript:alert(1)\">x</mi></math>")]
    [InlineData("<style>@import url(https://evil.example/x.css);</style>")]
    [InlineData("<link rel=\"stylesheet\" href=\"https://evil.example/x.css\">")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">")]
    [InlineData("<base href=\"https://evil.example/\">")]
    [InlineData("<template><img src=x onerror=alert(1)></template>")]
    [InlineData("<noscript><img src=x onerror=alert(1)></noscript>")]
    public void ActiveContentElementsVanishWithTheirContent(string html) => Assert.Equal(string.Empty, Clean(html));

    [Fact]
    public void EmbedDoesNotSwallowWhatFollowsIt() => Assert.Equal("<p>after</p>", Clean("<embed src=\"x.swf\"><p>after</p>"));

    [Fact]
    public void FormsLoseTheirTagsButKeepTheirText()
    {
        var output = Clean("<form action=\"https://evil.example\"><input name=\"x\"><button>Pay</button> now</form>");
        Assert.False(output.Contains("<form", StringComparison.Ordinal) || output.Contains("<input", StringComparison.Ordinal)
            || output.Contains("<button", StringComparison.Ordinal), output);
        Assert.Contains("Pay", output, StringComparison.Ordinal);
    }

    /// <summary>No dangerous tag, no on* handler inside a tag, no javascript: URL.</summary>
    private static void AssertNoActiveMarkup(string output, string input)
    {
        var lower = output.ToLowerInvariant();
        foreach (var piece in lower.Split('<').Skip(1))
        {
            var close = piece.IndexOf('>', StringComparison.Ordinal);
            var tag = close < 0 ? piece : piece[..close];
            foreach (var dangerous in new[] { "script", "iframe", "svg", "object", "embed", "style", "link", "meta", "base", "math", "form" })
            {
                Assert.False(tag.StartsWith(dangerous, StringComparison.Ordinal), $"{input} -> {output}");
            }

            var hasHandler = tag.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
                .Any(a => a.StartsWith("on", StringComparison.Ordinal) && a.Contains('=', StringComparison.Ordinal));
            Assert.False(hasHandler, $"{input} -> {output}");
        }

        Assert.False(lower.Contains("href=\"javascript:", StringComparison.Ordinal) || lower.Contains("src=\"javascript:", StringComparison.Ordinal), $"{input} -> {output}");
    }

    [Fact]
    public void MutationXssVectorsAreDefused()
    {
        var inputs = new[]
        {
            "<scr<script>ipt>alert(1)</scr</script>ipt>",
            "<img src=x onerror=alert(1)//",
            "<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\">",
            "<svg><style><img src=x onerror=alert(1)></style></svg>",
            "<math><mtext><table><mglyph><style><!--</style><img title=\"--&gt;&lt;/mglyph&gt;&lt;img&Tab;src=1&Tab;onerror=alert(1)&gt;\">",
            "<xmp><img src=x onerror=alert(1)></xmp>",
            "<textarea><img src=x onerror=alert(1)></textarea>",
            "<a href=\"&#106;avascript:alert(1)\">x</a>",
            "<a href=\"jav&#x09;ascript:alert(1)\">x</a>",
            "<a href=\"java\nscript:alert(1)\">x</a>",
            "<img src=\"x\" onerror=\"alert(1)\" onload=\"alert(2)\">",
            "<body onload=alert(1)><div onfocus=alert(1) tabindex=0>x</div></body>",
            "<p style=\"background:url(javascript:alert(1))\">x</p>",
            "<iframe srcdoc=\"<script>alert(1)</script>\"></iframe>",
            "<a href=\"https://example.com\" target=\"_blank\" rel=\"opener\">x</a>",
        };
        foreach (var html in inputs)
        {
            var output = Clean(html);
            AssertNoActiveMarkup(output, html);
            // Parsed again, the result does not change (nothing is left for the parser to reinterpret).
            Assert.True(Clean(output) == output, html);
        }
    }

    [Fact]
    public void OverlayAndResourceStylesAreDropped()
    {
        Assert.Equal(
            "<div style=\"width:100%;height:100%;color:red\">x</div>",
            Clean("<div style=\"position:fixed;top:0;left:0;width:100%;height:100%;z-index:9999;color:red\">x</div>"));
        Assert.Equal("<div>x</div>", Clean("<div style=\"background:url(https://evil.example/t.png)\">x</div>"));
        Assert.Equal("<div>x</div>", Clean("<div style=\"background-image:url(x)\">x</div>"));
        Assert.Equal("<div>x</div>", Clean("<div style=\"width:expression(alert(1))\">x</div>"));
        Assert.Equal("<div style=\"color:red\">x</div>", Clean("<div style=\"color:red;behavior:url(x.htc)\">x</div>"));
        Assert.Equal("<div>x</div>", Clean("<div style=\"c\\6flor:red\">x</div>"));
        Assert.Equal("<div>x</div>", Clean("<div style=\"opacity:0;transform:scale(9);filter:blur(1px)\">x</div>"));
        const string Fine = "<p style=\"color:#333;margin:0 0 10px 0;font-family:Arial,sans-serif\">x</p>";
        Assert.Equal(Fine, Clean(Fine));
    }

    [Fact]
    public void OutputIsBalancedAndIdempotent()
    {
        var once = Clean("<div><b>unclosed <i>tags<div>and <span>spans");
        Assert.Equal("<div><b>unclosed <i>tags<div>and <span>spans</span></div></i></b></div>", once);
        Assert.Equal(once, Clean(once));
    }

    [Fact]
    public void LinkAttributesBeyondTheHrefAreDropped() =>
        Assert.Equal("<a href=\"https://example.com\">x</a>", Clean("<a href=\"https://example.com\" target=\"_blank\" rel=\"opener\" download>x</a>"));

    [Fact]
    public void TextWithSpecialCharactersIsEscaped()
    {
        Assert.Equal("1 &lt; 2 &amp; 3 &gt; 2", Clean("1 < 2 & 3 > 2"));
        Assert.Equal("caf\u00e9 &amp; cr\u00e8me", Clean("caf&eacute; &amp; cr&egrave;me"));
    }

    [Fact]
    public void HugeInputIsReducedToTextWithoutParsing()
    {
        var html = "<p>" + string.Concat(Enumerable.Repeat("palavra ", 200_000)) + "</p>";
        Assert.True(Encoding.UTF8.GetByteCount(html) > QuotedHtmlSanitizer.MaxHtmlBytes);
        var output = Clean(html);
        Assert.True(Encoding.UTF8.GetByteCount(output) <= QuotedHtmlSanitizer.FallbackTextBytes + 16);
        Assert.DoesNotContain("<p>", output, StringComparison.Ordinal);
        Assert.StartsWith("palavra palavra", output, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyAndWhitespaceInput()
    {
        Assert.Equal(string.Empty, Clean(string.Empty));
        Assert.Equal(string.Empty, Clean("   "));
        Assert.Equal(string.Empty, Clean("<!-- only a comment -->"));
    }

    [Fact]
    public void SanitizingStaysFastOnHostileInput()
    {
        var watch = Stopwatch.StartNew();
        _ = Clean(string.Concat(Enumerable.Repeat("<div style=\"color:red\">", 30_000)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }
}
