using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>CidRewriterTests</c> (the HTML cases also live in <c>shared/vectors/web-cid.json</c>).</summary>
public sealed class CidRewriterTests
{
    private static string Rewrite(string html) =>
        CidRewriter.Rewrite(html, id => id is "logo" or "a b" ? "x-gn://app/c/" + id.Replace(" ", "%20", StringComparison.Ordinal) : null);

    [Fact]
    public void RewritesSrcBackgroundPosterAndSrcset()
    {
        Assert.Equal("<img src=\"x-gn://app/c/logo\">", Rewrite("<img src=\"cid:logo\">"));
        Assert.Equal("<td background='x-gn://app/c/logo'>", Rewrite("<td background='cid:logo'>"));
        Assert.Equal("<video poster=\"x-gn://app/c/logo\">", Rewrite("<video poster=\"CID:logo\">"));
        Assert.Equal(
            "<img srcset=\"x-gn://app/c/logo 1x, https://x.example/b.png 2x\">",
            Rewrite("<img srcset=\"cid:logo 1x, https://x.example/b.png 2x\">"));
    }

    [Fact]
    public void RewritesCssUrlsInStyleAttributesAndBlocks()
    {
        Assert.Equal(
            "<div style=\"background:url(x-gn://app/c/logo) no-repeat\">",
            Rewrite("<div style=\"background:url('cid:logo') no-repeat\">"));
        Assert.Equal("<style>.a{background:url(x-gn://app/c/logo)}</style>", Rewrite("<style>.a{background:url(cid:logo)}</style>"));
    }

    [Fact]
    public void DecodesEntitiesAndPercentEscapesInTheContentId()
    {
        Assert.Equal("<img src=\"x-gn://app/c/a%20b\">", Rewrite("<img src=\"cid:a%20b\">"));
        Assert.Equal("<img src=\"x-gn://app/c/logo\">", Rewrite("<img src=\"cid:&#108;ogo\">"));
    }

    [Fact]
    public void LeavesTextCommentsAndUnknownPartsAlone()
    {
        Assert.Equal("<p>see cid:logo in the text</p>", Rewrite("<p>see cid:logo in the text</p>"));
        Assert.Equal("<img src=\"cid:missing\">", Rewrite("<img src=\"cid:missing\">"));
        Assert.Equal("<img src=\"https://example.com/cid:logo\">", Rewrite("<img src=\"https://example.com/cid:logo\">"));
    }

    [Fact]
    public void ListsTheReferencedContentIds()
    {
        const string html = "<img src=\"cid:one\"><img src=\"cid:two\"><div style=\"background:url(cid:one)\"></div>";
        Assert.Equal(["one", "two"], CidRewriter.ReferencedContentIds(html));
    }
}
