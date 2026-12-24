using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>
/// Port of Swift <c>ContrastRuntimeTests</c>. The first three are the static parsing cases. The Swift fourth test drives the script
/// in a real WKWebView; here the script is checked against the Mac source (see <see cref="TheScriptIsTheMacScriptCharacterForCharacter"/>)
/// and it runs in a real WebView2 in the WIN-18 screen tests.
/// </summary>
public sealed class ContrastRuntimeTests
{
    private static ParsedColor Parse(string text) => CssColorParser.Parse(text) ?? throw new InvalidOperationException(text);

    [Fact]
    public void ParsesTranslucentHslAndNamedColours()
    {
        var translucent = Parse("rgba(0, 0, 0, 0.87)");
        Assert.Equal(ParsedColorKind.Translucent, translucent.Kind);
        Assert.Equal(0, translucent.Color.Luminance);
        Assert.True(Math.Abs(translucent.Alpha - 0.87) < 0.001);

        var grey = Parse("hsl(0, 0%, 40%)");
        Assert.Equal(ParsedColorKind.Solid, grey.Kind);
        Assert.True(Math.Abs(grey.Color.Red - 0.4) < 0.01 && Math.Abs(grey.Color.Green - 0.4) < 0.01);

        var green = Parse("hsl(120deg 100% 25%)");
        Assert.Equal(ParsedColorKind.Solid, green.Kind);
        Assert.True(green.Color.Green > 0.45 && green.Color.Red < 0.01);

        Assert.Equal(ParsedColorKind.Translucent, Parse("#00000080").Kind);
        Assert.NotNull(CssColorParser.Parse("dimgray"));
        Assert.Equal(ParsedColor.Inherit, Parse("transparent"));
        Assert.Equal(ParsedColor.Inherit, Parse("rgba(0,0,0,0)"));
    }

    [Fact]
    public void TranslucentTextIsRepairedAgainstItsBackground()
    {
        var page = new RgbColor(0x16 / 255.0, 0x18 / 255.0, 0x1D / 255.0);
        const string html = "<div style=\"background:#ffffff\"><p style=\"color:rgba(0,0,0,.87)\">x</p></div><p style=\"color:hsl(0,0%,10%)\">y</p>";
        var result = ContrastRepair.Repair(html, page, new RgbColor(0.9, 0.9, 0.9)).Html;

        // On the white card rgba(0,0,0,.87) is fine and stays; on the dark page hsl(0,0%,10%) is not and is repaired, !important.
        Assert.Contains("rgba(0,0,0,.87)", result, StringComparison.Ordinal);
        Assert.Contains("!important", result, StringComparison.Ordinal);
        Assert.DoesNotContain("hsl(0,0%,10%)", result, StringComparison.Ordinal);
    }

    [Fact]
    public void TranslucentTextInAStyleSheetIsAdaptedKeepingItsAlpha()
    {
        const string html = "<style>.h { color: rgba(0, 0, 0, 0.87) } .c { background: hsl(0, 0%, 98%) }</style><div class=\"c\"><h1 class=\"h\">x</h1></div>";
        var adapted = DarkAdaptation.Adapt(html);
        Assert.DoesNotContain("rgba(0, 0, 0, 0.87)", adapted, StringComparison.Ordinal);
        Assert.Contains("0.87)", adapted, StringComparison.Ordinal);
        Assert.DoesNotContain("hsl(0, 0%, 98%)", adapted, StringComparison.Ordinal);
    }

    [Fact]
    public void TheScriptIsTheMacScriptCharacterForCharacter()
    {
        // The repository checkout holds the Swift source; a package built outside it has nothing to compare with.
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        FileInfo? swift = null;
        while (directory is not null && swift is null)
        {
            var candidate = new FileInfo(Path.Combine(directory.FullName, "Packages", "GNativeKit", "Sources", "GNWeb", "MessageContrastScript.swift"));
            swift = candidate.Exists ? candidate : null;
            directory = directory.Parent;
        }

        if (swift is null)
        {
            return;
        }

        var text = File.ReadAllText(swift.FullName);
        const string opening = "static let source = \"\"\"\n";
        var start = text.IndexOf(opening, StringComparison.Ordinal) + opening.Length;
        var end = text.IndexOf("\n    \"\"\"", start, StringComparison.Ordinal);
        var lines = text[start..end].Split('\n').Select(line => line.StartsWith("    ", StringComparison.Ordinal) ? line[4..] : line);
        var unescaped = string.Join('\n', lines).Replace("\\\\", "\\", StringComparison.Ordinal);
        Assert.Equal(MessageContrastScript.Source, unescaped);
    }

    [Fact]
    public void TheScriptReportsItsRepairsOnTheRootElement()
    {
        Assert.Contains("data-gn-contrast", MessageContrastScript.Source, StringComparison.Ordinal);
        Assert.Contains("--gn-page-bg", MessageContrastScript.Source, StringComparison.Ordinal);
        Assert.Contains(".gn-body", MessageContrastScript.Source, StringComparison.Ordinal);
        Assert.Contains("var MAX = 5000;", MessageContrastScript.Source, StringComparison.Ordinal);

        // No page-world bridge: the contrast script only touches styles.
        Assert.DoesNotContain("webview", MessageContrastScript.Source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("postMessage", MessageContrastScript.Source, StringComparison.Ordinal);
        Assert.Contains("window.chrome.webview.postMessage", MessageScripts.HeightScript, StringComparison.Ordinal);
    }
}
