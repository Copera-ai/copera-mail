using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Tests of <see cref="RemoteRequestPolicy"/>, the WebView2 counterpart of WebKit's compiled rule lists (no Swift original).</summary>
public sealed class RemoteRequestPolicyTests
{
    [Fact]
    public void BlockedModeCutsEveryNetworkSchemeAndType()
    {
        var policy = new RemoteRequestPolicy(RemoteContent.Blocked);
        foreach (var kind in Enum.GetValues<ResourceKind>())
        {
            Assert.True(policy.ShouldBlock("https://cdn.example.com/a.png", kind), kind.ToString());
            Assert.True(policy.ShouldBlock("HTTP://cdn.example.com/a.png", kind), kind.ToString());
        }

        Assert.True(policy.ShouldBlock("wss://x.example/socket", ResourceKind.WebSocket));
        Assert.True(policy.ShouldBlock("ws://x.example/socket", ResourceKind.Other));
        Assert.True(policy.ShouldBlock("ftp://x.example/file", ResourceKind.Document));
    }

    [Fact]
    public void OurSchemeAndDataUrlsNeverMatch()
    {
        var policy = new RemoteRequestPolicy(RemoteContent.Blocked);
        Assert.False(policy.ShouldBlock("x-gn://app/t/1/m/0?r=1", ResourceKind.Document));
        Assert.False(policy.ShouldBlock("x-gn://app/t/1/c/0/logo", ResourceKind.Image));
        Assert.False(policy.ShouldBlock("data:image/gif;base64,R0lGODlhAQABAAAAACw=", ResourceKind.Image));
        Assert.False(policy.ShouldBlock("about:blank", ResourceKind.Document));
    }

    [Fact]
    public void ImagesAllowedLetsOnlyImagesThrough()
    {
        var policy = new RemoteRequestPolicy(RemoteContent.ImagesAllowed);
        Assert.False(policy.ShouldBlock("https://cdn.example.com/hero.png", ResourceKind.Image));
        foreach (var kind in Enum.GetValues<ResourceKind>().Where(kind => kind != ResourceKind.Image))
        {
            Assert.True(policy.ShouldBlock("https://cdn.example.com/a.css", kind), kind.ToString());
        }

        Assert.True(policy.ShouldBlock("wss://x.example/socket", ResourceKind.Image));
    }

    [Fact]
    public void TrackersStayBlockedWhenImagesLoadAndMailerContentImagesDoNot()
    {
        var policy = new RemoteRequestPolicy(RemoteContent.ImagesAllowed);
        Assert.True(policy.ShouldBlock("https://pixel.mailtrack.io/anything.png", ResourceKind.Image));
        Assert.True(policy.ShouldBlock("https://email.mailgun.org/o/abc123", ResourceKind.Image));
        Assert.False(policy.ShouldBlock("https://img.mailgun.org/c/hero.png", ResourceKind.Image));
        Assert.False(policy.ShouldBlock("https://email.mailgun.org/img/banner.jpg", ResourceKind.Image));
        Assert.True(policy.ShouldBlock("https://shop.example/wf/open?id=1", ResourceKind.Image));
        Assert.True(policy.ShouldBlock("https://shop.example/open.gif", ResourceKind.Image));

        var withoutTrackers = new RemoteRequestPolicy(RemoteContent.ImagesAllowed, blockTrackers: false);
        Assert.False(withoutTrackers.ShouldBlock("https://pixel.mailtrack.io/anything.png", ResourceKind.Image));
    }

    [Fact]
    public void TheJsonListsAndTheDataRulesAgree()
    {
        foreach (var remote in new[] { RemoteContent.Blocked, RemoteContent.ImagesAllowed })
        {
            var fromLists = ContentRules.Lists(remote).Select(list => System.Text.Json.JsonDocument.Parse(list.Json).RootElement.GetArrayLength()).Sum();
            Assert.Equal(ContentRules.Rules(remote).Count, fromLists);
        }
    }
}
