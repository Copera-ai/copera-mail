using System.Text.RegularExpressions;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>DarkAdaptationTests</c>: true dark adaptation, table fidelity and image-only mailers (fictitious HTML).</summary>
public sealed class DarkAdaptationTests
{
    private static readonly MessageAppearance Appearance = new(
        IsDark: true, TextHex: "#E6E8EE", SecondaryTextHex: "#A3AAB8", LinkHex: "#5AA2FF", RuleHex: "#3A3F4B", CodeBackgroundHex: "#1A1D24",
        BackgroundHex: "#16181D");

    private static readonly RgbColor Page = new(0x16 / 255.0, 0x18 / 255.0, 0x1D / 255.0);

    private const string OpenAiLike = """
        <table width="100%" bgcolor="#ffffff"><tr><td style="background-color:#ffffff;font-family:sans-serif">
        <table bgcolor="#ffffff"><tr><td bgcolor="#ffffff"><img src="data:image/gif;base64,R0lGODlhAQABAAAAACw=" width="32" height="32"></td></tr></table>
        <h1 style="color:#202123">Your plan</h1><p style="color:#353740">Thanks for subscribing.</p><p style="color:#6e6e80">Receipt 0001</p>
        <a href="https://example.com/a" style="background-color:#10a37f;color:#ffffff;padding:8px">Open dashboard</a></td></tr></table>
        """;

    private const string GitHubLike = """
        <style>.card { background: #f6f8fa; border: 1px solid #d0d7de; color: #24292f } a.link { color: #0969da }</style>
        <div class="card"><p>Pull request merged</p><a class="link" href="https://example.com/pr">View it</a></div>
        """;

    private const string BetterStackLike = """
        <table width="100%" bgcolor="#0e1116"><tr><td style="background:#0e1116;color:#e6edf3"><h2 style="color:#ffffff">Incident resolved</h2>
        <p style="color:#9da7b3">Fictional monitor is up again.</p>
        <div style="background:#ffffff;color:#111111;padding:8px">Light card inside</div></td></tr></table>
        """;

    private const string XLike = """
        <table width="100%" bgcolor="#000000"><tr><td style="background-color:#000000"><h1 style="color:#ffffff">Confirm</h1>
        <p style="color:#2f3336">Your code is 123456</p><a style="background:#000000;border:1px solid #eff3f4;color:#ffffff">Confirm</a></td></tr></table>
        """;

    private const string ActionsTable = """
        <table width="600" style="width:600px"><tr><th width="120" style="text-align:left">Status</th><th>Job</th></tr>
        <tr><td width="120"><img src="data:image/gif;base64,R0lGODlhAQABAAAAACw=" width="16" height="16"> Failed</td><td>build</td></tr></table>
        """;

    private static string Build(string html) => MessageDocument.Build(html, string.Empty, null, 1, 0, Appearance, preventTracking: true).Html;

    private static RgbColor Colour(string hex) => CssColorParser.Parse(hex) is { Kind: ParsedColorKind.Solid } solid ? solid.Color : new RgbColor(0, 0, 0);

    private static List<RgbColor> Hexes(string property, string html)
    {
        var body = html.Split("class=\"gn-body\">").Last();
        var pattern = "(?<![\\w-])" + property + "\\s*[:=]\\s*\"?(#[0-9a-fA-F]{6})";
        return Regex.Matches(body, pattern).Select(match => Colour(match.Groups[1].Value)).ToList();
    }

    [Fact]
    public void ALightMailBecomesTrulyDark()
    {
        var html = Build(OpenAiLike);
        var backgrounds = Hexes("background-color", html).Concat(Hexes("bgcolor", html)).ToList();
        Assert.NotEmpty(backgrounds);

        // Every neutral surface is dark; the brand button keeps its colour.
        foreach (var background in backgrounds.Where(background => background != Colour("#10a37f")))
        {
            Assert.True(background.OkLab.Lightness < 0.3);
        }

        var text = Hexes("color", html);

        // Body text (the three paragraph colours) reads on the adapted dark background at 7:1.
        Assert.True(text.Count >= 3, $"{string.Join(",", text.Select(c => c.Hex))} in {html}");
        foreach (var shade in text.Take(3))
        {
            Assert.True(RgbColor.Contrast(shade, Page) >= 7, $"{shade.Hex} {RgbColor.Contrast(shade, Page)} in {html}");
        }

        Assert.Contains("#10a37f", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBrandButtonKeepsItsHueAndItsTextReads()
    {
        var html = Build(OpenAiLike);
        Assert.Contains("background-color:#10a37f", html, StringComparison.Ordinal);
        Assert.Contains("width=\"32\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("filter", html, StringComparison.Ordinal);
    }

    [Fact]
    public void StyleSheetColoursAreAdaptedToo()
    {
        var html = Build(GitHubLike);
        Assert.DoesNotContain("#f6f8fa", html, StringComparison.Ordinal);
        Assert.DoesNotContain("#24292f", html, StringComparison.Ordinal);
        Assert.Contains("border: 1px solid #", html, StringComparison.Ordinal);
        Assert.DoesNotContain("#d0d7de", html, StringComparison.Ordinal);

        // Blue link colour keeps its hue (blue dominant) but is lightened to read.
        var link = Hexes("color", html).Cast<RgbColor?>().LastOrDefault();
        Assert.NotNull(link);
        Assert.True(link.Value.Blue > link.Value.Red);
        Assert.True(RgbColor.Contrast(link.Value, Page) >= 4.5);
    }

    [Fact]
    public void AMailThatIsAlreadyDarkPassesThrough()
    {
        Assert.Equal(BetterStackLike, DarkAdaptation.Adapt(BetterStackLike));
        var document = MessageDocument.Build(BetterStackLike, string.Empty, 1, 0, Appearance);
        Assert.False(document.UsesPaper);
        Assert.Contains("#0e1116", document.Html, StringComparison.Ordinal);
        Assert.Contains("background:#ffffff", document.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void ASendersOwnDarkStylesAreHonoured()
    {
        const string html = "<style>@media (prefers-color-scheme: dark) { .b { background:#000 } } .b { background:#ffffff }</style><div class=\"b\">x</div>";
        Assert.Equal(html, DarkAdaptation.Adapt(html));
    }

    [Fact]
    public void ABlackPanelStaysBlackAndItsDarkTextBecomesLight()
    {
        var html = Build(XLike);
        Assert.Contains("bgcolor=\"#000000\"", html, StringComparison.Ordinal);
        var black = Colour("#000000");
        foreach (var shade in Hexes("color", html))
        {
            Assert.True(RgbColor.Contrast(shade, black) >= 7);
        }
    }

    [Fact]
    public void ImagesAreNeverTouched()
    {
        const string image = "<img src=\"data:image/gif;base64,R0lGODlhAQABAAAAACw=\" style=\"background-color:#ffffff\" width=\"40\">";
        var html = Build($"<table bgcolor=\"#ffffff\"><tr><td>{image}</td></tr></table>");
        Assert.Contains("src=\"data:image/gif;base64,R0lGODlhAQABAAAAACw=\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("filter", html, StringComparison.Ordinal);
        Assert.DoesNotContain("invert", html, StringComparison.Ordinal);
    }

    // MARK: Table fidelity

    [Fact]
    public void WidthsSurviveAndNarrowColumnsDoNotCollapse()
    {
        var document = Build(ActionsTable);
        Assert.Contains("<th width=\"120\"", document, StringComparison.Ordinal);
        Assert.Contains("width=\"16\" height=\"16\"", document, StringComparison.Ordinal);
        Assert.Contains("style=\"width:600px\"", document, StringComparison.Ordinal);
        Assert.DoesNotContain("break-all", document, StringComparison.Ordinal);
        Assert.DoesNotContain("overflow-wrap: anywhere", document, StringComparison.Ordinal);
        Assert.Contains(".gn-body td, .gn-body th { overflow-wrap: normal; word-break: normal; }", document, StringComparison.Ordinal);
        Assert.Contains(".gn-body td img, .gn-body th img { max-width: none; }", document, StringComparison.Ordinal);
    }

    // MARK: Image-only mailers

    [Fact]
    public void ContentImagesOnAMailerDomainRenderAndPixelsDoNot()
    {
        const string source = """
            <table width="600"><tr><td><a href="https://click.mailgun.org/c/1"><img src="https://img.mailgun.org/c/hero.png" width="600"></a></td></tr>
            <tr><td><img src="https://email.mailgun.org/img/banner.jpg" width="600" height="120"></td></tr></table>
            <img src="https://email.mailgun.org/o/abc123" width="1" height="1"><img src="https://email.mailgun.org/o/def456">
            """;
        var document = MessageDocument.Build(source, string.Empty, 1, 0, Appearance);
        Assert.Contains("https://img.mailgun.org/c/hero.png", document.Html, StringComparison.Ordinal);
        Assert.Contains("https://email.mailgun.org/img/banner.jpg", document.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", document.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("def456", document.Html, StringComparison.Ordinal);
        Assert.Equal(2, document.Report.RemoteImageCount);
        Assert.Equal(["email.mailgun.org"], document.Report.BlockedTrackers.ToArray());
    }

    [Fact]
    public void TheNetworkRulesKeepMailerContentImages()
    {
        var filters = ContentRules.BlockTrackersRules.Select(rule => rule.UrlFilter).ToList();
        Assert.DoesNotContain("^https?://[^/]*mailgun\\.org/", filters);
        Assert.Contains("^https?://[^/]*mailgun\\.org/o/", filters);
    }
}
