using System.Diagnostics;
using GNative.Core.Mime;

namespace GNative.Core.Tests.Mime;

public class HtmlTests
{
    [Fact]
    public void Escaping()
    {
        Assert.Equal("a &lt; b &amp; c &gt; d \"q\"", HtmlText.EscapeText("a < b & c > d \"q\""));
        Assert.Equal("a&quot;b&#39;c&lt;d&gt;&amp;", HtmlText.EscapeAttribute("a\"b'c<d>&"));
    }

    [Fact]
    public void PlainTextBecomesHtmlLines()
    {
        Assert.Equal("a &amp; b<br>c &lt;d&gt;<br><br>e", HtmlText.PlainTextToHtml("a & b\r\nc <d>\n\ne"));
        Assert.Equal(string.Empty, HtmlText.PlainTextToHtml(string.Empty));
    }

    [Fact]
    public void EntitiesNamedNumericAndUnknown()
    {
        Assert.Equal("Caf\u00e9 & \u00e9 \u00e9 \u20ac \u00a0x", HtmlText.DecodeEntities("Caf&eacute; &amp; &#233; &#xE9; &euro; &nbsp;x"));
        Assert.Equal("&unknown; &amp", HtmlText.DecodeEntities("&unknown; &amp"));
        Assert.Equal("a & b", HtmlText.DecodeEntities("a & b"));
        Assert.Equal("\uFFFD \uFFFD \uFFFD", HtmlText.DecodeEntities("&#0; &#xD800; &#99999999;"));
        Assert.Equal("<tag>", HtmlText.DecodeEntities("&lt;tag&gt;"));
    }

    [Fact]
    public void Latin1EntityTableIsAligned()
    {
        Assert.Equal(0xA0, HtmlText.NamedEntity("nbsp"));
        Assert.Equal('\u00A9', HtmlText.NamedEntity("copy"));
        Assert.Equal('\u00C0', HtmlText.NamedEntity("Agrave"));
        Assert.Equal('\u00E9', HtmlText.NamedEntity("eacute"));
        Assert.Equal('\u00FF', HtmlText.NamedEntity("yuml"));
        Assert.Equal('\u00F7', HtmlText.NamedEntity("divide"));
        Assert.Equal('\u00DF', HtmlText.NamedEntity("szlig"));
    }

    [Fact]
    public void ScannerTokenizesTagsTextAndComments()
    {
        var tokens = HtmlText.Scan("a<b class=\"x>y\">t</b><!-- c --><br/>& < 3");
        Assert.Equal(HtmlText.TokenKind.Text, tokens[0].Kind);
        Assert.Equal("a", tokens[0].Text);
        Assert.Equal(HtmlText.TokenKind.Open, tokens[1].Kind);
        Assert.Equal("b", tokens[1].Name);
        Assert.Contains("x>y", tokens[1].Attributes, StringComparison.Ordinal);
        Assert.Equal("t", tokens[2].Text);
        Assert.Equal(HtmlText.TokenKind.Close, tokens[3].Kind);
        Assert.Equal("b", tokens[3].Name);
        Assert.Equal(HtmlText.TokenKind.Ignored, tokens[4].Kind);
        Assert.Equal(HtmlText.TokenKind.Open, tokens[5].Kind);
        Assert.Equal("br", tokens[5].Name);
        Assert.True(tokens[5].SelfClosing);
        var rest = string.Concat(tokens.Skip(6).Where(t => t.Kind == HtmlText.TokenKind.Text).Select(t => t.Text));
        Assert.Equal("& < 3", rest);
    }

    [Fact]
    public void ScannerTreatsScriptAndStyleAsRawText()
    {
        var tokens = HtmlText.Scan("<script>if (a<b) {}</script>x");
        Assert.Equal(HtmlText.TokenKind.Text, tokens[1].Kind);
        Assert.Equal("if (a<b) {}", tokens[1].Text);
        Assert.Equal(HtmlText.TokenKind.Close, tokens[2].Kind);
        Assert.Equal("script", tokens[2].Name);
    }

    [Fact]
    public void ScannerSurvivesTruncatedInput()
    {
        foreach (var input in new[] { "<", "<a", "<a href=\"x", "<!--", "<!-- x", "</", "</a", "<script>x", "<<<>>>" })
        {
            _ = HtmlText.Scan(input).Count;
        }
    }

    [Fact]
    public void LinksComeInDocumentOrderWithoutRepeats()
    {
        var html = "<aside>x</aside><a class=\"b\" HREF='https://a.example/x?y=1&amp;z=2'>go</a>"
            + "<A href=\"mailto:a@example.com\">m</A><a href=\"https://a.example/x?y=1&z=2\">again</a>"
            + "<a href=\"http://b.example/\">b</a><a>none</a>";
        Assert.Equal(["https://a.example/x?y=1&z=2", "http://b.example/"], HtmlText.Links(html));
    }

    [Fact]
    public void AttributesAreFoundCaseInsensitively()
    {
        Assert.Equal("a&b", HtmlText.Attribute(" HREF=\"a&amp;b\" class='x y'", "href"));
        Assert.Equal("x y", HtmlText.Attribute(" HREF=\"a\" class='x y'", "class"));
        Assert.Equal("main", HtmlText.Attribute(" data-x=1 id=main", "id"));
        Assert.Equal(string.Empty, HtmlText.Attribute(" disabled ", "disabled"));
        Assert.Null(HtmlText.Attribute(" a=b", "c"));
    }

    [Fact]
    public void TextFromSimpleHtml()
    {
        Assert.Equal("Hello\nWorld", HtmlText.ToText("<div>Hello<br>World</div>"));
        Assert.Equal("One\n\nTwo", HtmlText.ToText("<p>One</p><p>Two</p>"));
        Assert.Equal("a\nb", HtmlText.ToText("<div>a</div><div>b</div>"));
        Assert.Equal("Caf\u00e9 & cr\u00e8me", HtmlText.ToText("Caf&eacute; &amp; cr&egrave;me"));
    }

    [Fact]
    public void WhitespaceCollapsesOutsidePre()
    {
        Assert.Equal("a b c", HtmlText.ToText("<div>a   b\n\n  c</div>"));
        Assert.Equal("foo bar", HtmlText.ToText("<b>foo</b> <i>bar</i>"));
        Assert.Equal("a  b\n  c", HtmlText.ToText("<pre>a  b\n  c</pre>"));
    }

    [Fact]
    public void HiddenElementsAreDropped() =>
        Assert.Equal("Hi", HtmlText.ToText("<head><title>T</title><style>p{}</style></head><body>Hi<script>x()</script></body>"));

    [Fact]
    public void ListsLinksAndImages()
    {
        Assert.Equal("* one\n* two", HtmlText.ToText("<ul><li>one</li><li>two</li></ul>"));
        Assert.Equal("our site <https://example.com/x>", HtmlText.ToText("<a href=\"https://example.com/x\">our site</a>"));
        Assert.Equal("https://example.com", HtmlText.ToText("<a href=\"https://example.com\">https://example.com</a>"));
        Assert.Equal("a@example.com", HtmlText.ToText("<a href=\"mailto:a@example.com\">a@example.com</a>"));
        Assert.Equal("click", HtmlText.ToText("<a href=\"javascript:x()\">click</a>"));
        Assert.Equal("a[image: Logo]b", HtmlText.ToText("a<img src=x alt=\"Logo\">b"));
    }

    [Fact]
    public void BlockquotesArePrefixedWithMarkers() =>
        Assert.Equal(
            "reply\n\n> quoted\n> more\n>\n> > deeper",
            HtmlText.ToText("<div>reply</div><blockquote>quoted<br>more<blockquote>deeper</blockquote></blockquote>"));

    [Fact]
    public void SignatureDelimiterKeepsItsTrailingSpace()
    {
        Assert.Equal("Hi\n-- \nAna", HtmlText.ToText("<div>Hi</div><span class=\"gmail_signature_prefix\">-- </span><br><div>Ana</div>"));
        Assert.Equal("a\n-- \nb", HtmlText.ToText("a<br>--<br>b"));
        // Only the whole line "--" counts.
        Assert.Equal("a\n-- b\nc", HtmlText.ToText("a<br>-- b<br>c"));
    }

    [Fact]
    public void ExplicitBlankLines()
    {
        Assert.Equal("a\n\nb", HtmlText.ToText("a<br><br>b"));
        Assert.Equal("a\n\nb", HtmlText.ToText("<div>a</div><div><br></div><div>b</div>"));
    }

    [Fact]
    public void HostileNestingStaysCheap()
    {
        var watch = Stopwatch.StartNew();
        var html = string.Concat(Enumerable.Repeat("<blockquote>", 50_000)) + "deep" + string.Concat(Enumerable.Repeat("</blockquote>", 50_000));
        Assert.Equal(string.Concat(Enumerable.Repeat("> ", HtmlText.MaxQuoteMarkers)) + "deep", HtmlText.ToText(html));
        var divs = string.Concat(Enumerable.Repeat("<div>", 100_000)) + "x" + string.Concat(Enumerable.Repeat("</div>", 100_000));
        Assert.Equal("x", HtmlText.ToText(divs));
        _ = HtmlText.ToText(string.Concat(Enumerable.Repeat("<a href=\"https://x.example\">", 50_000)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Fact]
    public void VisibleTextIgnoresMarkupAndBlanks()
    {
        Assert.Equal(string.Empty, HtmlText.VisibleText("<div> <br> &nbsp; </div>"));
        Assert.Equal("Hello big world", HtmlText.VisibleText("<div>Hello <b>big</b>   world</div><script>x</script>"));
        Assert.Equal(string.Empty, HtmlText.VisibleText("<style>p{}</style>"));
    }

    [Fact]
    public void CidReferencesAreCollectedNormalized()
    {
        var html = "<img src=\"cid:Logo@Example\"><img src='CID:b%40c'><div style=\"background:url(cid:bg1)\"></div>"
            + "<img src=\"cid:Logo@Example\"><a href=\"https://x.y/cid:no\">z</a>";
        var found = HtmlText.CidReferences(html);
        Assert.Contains("logo@example", found);
        Assert.Contains("b@c", found);
        Assert.Contains("bg1", found);
        // No duplicates.
        Assert.Single(found, "logo@example");
    }
}
