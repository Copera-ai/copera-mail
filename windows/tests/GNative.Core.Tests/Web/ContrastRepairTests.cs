using System.Text.RegularExpressions;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>ContrastRepairTests</c>: fictitious HTML that mimics the structure of senders that were unreadable in the dark theme.</summary>
public sealed partial class ContrastRepairTests
{
    private const string DarkTextNoBackground = """
        <div><h2 style="color:#24292f;font-size:18px">Run failed: CI</h2><p style="color:#57606a">build - main (fictional-repo)</p><p style="color: #8c959f">2 jobs failed</p></div>
        """;

    private const string NearBlackPanel = """
        <table width="100%" bgcolor="#0b0b0b"><tr><td style="background-color:#0b0b0b"><h1 style="color:#1c1c1c">Confirm your address</h1><p style="color:#2b2b2b">Your code is</p><p style="color:#333333;font-size:28px">123456</p></td></tr></table>
        """;

    private const string LightBrandedLayout = """
        <table width="600" bgcolor="#ffffff" style="background-color:#ffffff"><tr><td style="background:#f4f4f6;color:#222222"><font color="#444444">New items from fictional shops</font></td></tr></table>
        """;

    private static readonly MessageAppearance Appearance = new(
        IsDark: true, TextHex: "#E6E8EE", SecondaryTextHex: "#A3AAB8", LinkHex: "#5AA2FF", RuleHex: "#3A3F4B", CodeBackgroundHex: "#1A1D24",
        BackgroundHex: "#16181D");

    private static readonly RgbColor DarkPage = new(0x16 / 255.0, 0x18 / 255.0, 0x1D / 255.0);
    private static readonly RgbColor LightPage = new(1, 1, 1);

    [GeneratedRegex(@"(?<![\w-])color:\s*(#[0-9a-fA-F]{6})")]
    private static partial Regex ColourDeclaration();

    private static RgbColor Color(string hex) => CssColorParser.Parse(hex) is { Kind: ParsedColorKind.Solid } solid ? solid.Color : new RgbColor(0, 0, 0);

    /// <summary>Every colour the repaired inline styles end with, in order.</summary>
    private static List<RgbColor> TextColours(string html) =>
        ColourDeclaration().Matches(html).Select(match => Color(match.Groups[1].Value)).ToList();

    [Fact]
    public void DarkTextWithoutBackgroundIsLightenedOnTheDarkPage()
    {
        var result = ContrastRepair.Repair(DarkTextNoBackground, DarkPage, Color("#E6E8EE"));
        var colours = TextColours(result.Html);
        Assert.Equal(3, colours.Count);

        // The two darkest were repaired (aim 7:1); the lightest already passed 4.5:1 and is left as the sender wrote it.
        Assert.True(RgbColor.Contrast(colours[0], DarkPage) >= 7);
        Assert.True(RgbColor.Contrast(colours[1], DarkPage) >= 7);
        Assert.True(RgbColor.Contrast(colours[2], DarkPage) >= 4.5);
        Assert.False(result.Signals.IsHeavilyDesigned);
    }

    [Fact]
    public void NearBlackPanelKeepsItsBackgroundAndGetsReadableText()
    {
        var result = ContrastRepair.Repair(NearBlackPanel, DarkPage, Color("#E6E8EE"));
        var panel = Color("#0b0b0b");
        var colours = TextColours(result.Html);
        Assert.Equal(3, colours.Count);

        // Repaired text aims for 7:1; the 28px paragraph is large text and aims for 4.5:1.
        Assert.True(RgbColor.Contrast(colours[0], panel) >= 7);
        Assert.True(RgbColor.Contrast(colours[1], panel) >= 7);
        Assert.True(RgbColor.Contrast(colours[2], panel) >= 4.5);
        Assert.Contains("bgcolor=\"#0b0b0b\"", result.Html, StringComparison.Ordinal);
        Assert.False(result.Signals.IsHeavilyDesigned);
    }

    [Fact]
    public void ATextColourThatAlreadyPassesIsLeftAlone()
    {
        const string html = "<p style=\"color:#ffffff\">fine</p><p style=\"color: #E6E8EE; margin:0\">fine</p>";
        Assert.Equal(html, ContrastRepair.Repair(html, DarkPage, Color("#E6E8EE")).Html);
    }

    [Fact]
    public void LightOnLightIsDarkenedInTheLightTheme()
    {
        const string html = "<div style=\"background-color:#ffffff\"><span style=\"color:#eeeeee\">faint</span></div>";
        var result = ContrastRepair.Repair(html, LightPage, Color("#1d1d1f"));
        Assert.True(RgbColor.Contrast(TextColours(result.Html)[0], LightPage) >= 7);
    }

    [Fact]
    public void ABackgroundWithoutTextColourFixesTheInheritedColour()
    {
        // Theme text (light) inside a light panel: the panel needs dark text.
        const string html = "<div style=\"background:#ffffff\"><p>x</p></div>";
        var result = ContrastRepair.Repair(html, DarkPage, Color("#E6E8EE"));
        Assert.True(RgbColor.Contrast(TextColours(result.Html)[0], LightPage) >= 4.5);
    }

    [Fact]
    public void ImageBackgroundsAndHiddenElementsAreSkipped()
    {
        const string html = "<div style=\"background-image:url(cid:hero);color:#111111\">a</div><p style=\"display:none;color:#111111\">b</p>";
        Assert.Equal(html, ContrastRepair.Repair(html, DarkPage, Color("#E6E8EE")).Html);
    }

    [Fact]
    public void HueIsKept()
    {
        var adjusted = ContrastRepair.Adjusted(Color("#0b3d91"), DarkPage, 4.5);
        Assert.True(RgbColor.Contrast(adjusted, DarkPage) >= 4.5);
        Assert.True(adjusted.Blue > adjusted.Red && adjusted.Blue > adjusted.Green);
    }

    [Fact]
    public void TheCapStopsTheWorkWithoutBreakingTheDocument()
    {
        const string span = "<span style=\"color:#111111\">x</span>";
        var html = string.Concat(Enumerable.Repeat(span, ContrastRepair.ElementCap + 50));
        var result = ContrastRepair.Repair(html, DarkPage, Color("#E6E8EE")).Html;
        Assert.NotEqual(html, result);
        Assert.False(result.StartsWith("<span style=\"color:#111111\">", StringComparison.Ordinal));
        Assert.EndsWith(span, result, StringComparison.Ordinal);
    }

    // MARK: Theme choice

    [Fact]
    public void AlwaysLightIsThePaperCardAndAutomaticNeverIs()
    {
        var light = Appearance with { DarkMode = MessageDarkMode.AlwaysLight };
        var paper = MessageDocument.Build(LightBrandedLayout, string.Empty, 1, 0, light);
        Assert.True(paper.UsesPaper);
        Assert.Contains("background: #ffffff", paper.Html, StringComparison.Ordinal);
        Assert.True(MessageDocument.Build(null, "hi", 1, 0, light).UsesPaper);
        var automatic = MessageDocument.Build(LightBrandedLayout, string.Empty, 1, 0, Appearance);
        Assert.False(automatic.UsesPaper);
        Assert.DoesNotContain("filter", automatic.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLightThemeIsNeverPaperAndNeverFiltered()
    {
        var light = Appearance with { IsDark = false, BackgroundHex = null };
        var document = MessageDocument.Build(LightBrandedLayout, string.Empty, 1, 0, light);
        Assert.False(document.UsesPaper);
        Assert.DoesNotContain("filter", document.Html, StringComparison.Ordinal);
        Assert.Contains("bgcolor=\"#ffffff\"", document.Html, StringComparison.Ordinal);
    }
}
