using GNative.Desktop.Composer;

namespace GNative.Desktop.Tests.Composer;

/// <summary>Ported from ComposerBridgeParsingTests in ComposerBridgeTests.swift. The page tests live in the app's editor self-test.</summary>
public class ComposerBridgeTests
{
    [Fact]
    public void ParsesTheKnownMessages()
    {
        Assert.IsType<ComposerBridgeMessage.Ready>(ComposerBridgeMessage.Parse("""{"type":"ready"}"""));
        Assert.IsType<ComposerBridgeMessage.Change>(ComposerBridgeMessage.Parse("""{"type":"change"}"""));
        Assert.IsType<ComposerBridgeMessage.AiBar>(ComposerBridgeMessage.Parse("""{"type":"aiBar"}"""));
        Assert.Equal(new ComposerBridgeMessage.Empty(true), ComposerBridgeMessage.Parse("""{"type":"empty","empty":true}"""));
        Assert.Equal(new ComposerBridgeMessage.Images(2048), ComposerBridgeMessage.Parse("""{"type":"images","bytes":2048}"""));
        var raw = """{"type":"state","state":{"bold":true,"align":"center","link":"https://example.com","collapsed":false,"ul":false}}""";
        var state = Assert.IsType<ComposerBridgeMessage.State>(ComposerBridgeMessage.Parse(raw));
        Assert.True(state.Format.Bold);
        Assert.Equal("center", state.Format.Alignment);
        Assert.Equal("https://example.com", state.Format.Link);
        Assert.False(state.Format.SelectionIsCollapsed);
        Assert.False(state.Format.UnorderedList);
    }

    [Fact]
    public void ForwardsAShortcutTheEditorCannotUse()
    {
        var key = Assert.IsType<ComposerBridgeMessage.Key>(ComposerBridgeMessage.Parse("""{"type":"key","key":"k","ctrl":true}"""));
        Assert.Equal("k", key.Chord.Key);
        Assert.True(key.Chord.Ctrl);
        Assert.False(key.Chord.Shift);
    }

    [Fact]
    public void RejectsEverythingElse()
    {
        Assert.Null(ComposerBridgeMessage.Parse("""{"type":"openUrl","url":"file:///etc/passwd"}"""));
        Assert.Null(ComposerBridgeMessage.Parse("""{"type":"empty"}"""));
        Assert.Null(ComposerBridgeMessage.Parse("not json"));
        Assert.Null(ComposerBridgeMessage.Parse("42"));
        Assert.Null(ComposerBridgeMessage.Parse(null));
        Assert.Null(ComposerBridgeMessage.Parse("""{"type":"key","key":""}"""));
        Assert.Equal(new ComposerBridgeMessage.Images(0), ComposerBridgeMessage.Parse("""{"type":"images","bytes":-5}"""));
    }

    [Fact]
    public void TheThemeOnlyAcceptsHexColours()
    {
        var theme = new ComposerTheme("#112233", "red; } body{", "#abcdef", "#000000", "url(x)", true);
        Assert.Equal(new HashSet<string> { "--gn-text", "--gn-muted", "--gn-rule" }, theme.Declarations.Keys.ToHashSet());
    }

    [Fact]
    public void ScriptCallsCarryTheirArgumentsAsJsonData()
    {
        var call = ComposerScripts.Call("setContent", "<div>\"</script>");
        Assert.StartsWith("window.gnComposer.setContent(\"", call, StringComparison.Ordinal);
        Assert.DoesNotContain("<", call, StringComparison.Ordinal);
        Assert.DoesNotContain("</script>", call, StringComparison.Ordinal);
        Assert.Equal(2, call.Count(c => c == '"'));
        Assert.Throws<ArgumentException>(() => ComposerScripts.Call("eval", "1"));
    }

    [Fact]
    public void TheShimsDoNotOpenTheBridgeToAnythingElse()
    {
        Assert.Contains("window.chrome.webview.postMessage", ComposerScripts.BridgeShim, StringComparison.Ordinal);
        Assert.DoesNotContain("allow-scripts", ComposerScripts.WindowsKeys, StringComparison.Ordinal);
        Assert.Contains("aiBar", ComposerScripts.WindowsKeys, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePageCspBlocksScripts()
    {
        Assert.DoesNotContain("script-src", HostSecurityProbe.ComposerCsp, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", HostSecurityProbe.ComposerCsp, StringComparison.Ordinal);
    }
}

internal static class HostSecurityProbe
{
    public const string ComposerCsp = GNative.Desktop.Reader.HostSecurity.ComposerPageCsp;
}
