using System.Text.Json;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>ContentRulesAndTrackerTests</c>.</summary>
public sealed class ContentRulesAndTrackerTests
{
    private static List<JsonElement> Parse(string json) => JsonDocument.Parse(json).RootElement.EnumerateArray().ToList();

    private static List<string> Filters(IEnumerable<JsonElement> rules) =>
        rules.Select(rule => rule.GetProperty("trigger").GetProperty("url-filter").GetString()!).ToList();

    private static bool HasResourceType(JsonElement rule) => rule.GetProperty("trigger").TryGetProperty("resource-type", out _);

    [Fact]
    public void BlockAllCoversHttpWebSocketsAndFtpForEveryType()
    {
        var rules = Parse(ContentRules.BlockAllRemote);
        Assert.Equal(["^https?://", "^wss?://", "^ftp://"], Filters(rules));
        foreach (var rule in rules)
        {
            Assert.Equal("block", rule.GetProperty("action").GetProperty("type").GetString());

            // No resource-type: applies to images too.
            Assert.False(HasResourceType(rule));
        }
    }

    [Fact]
    public void ExceptImagesNeverListsTheImageType()
    {
        var rules = Parse(ContentRules.BlockRemoteExceptImages);
        var types = rules[0].GetProperty("trigger").GetProperty("resource-type").EnumerateArray().Select(item => item.GetString()).ToList();
        Assert.DoesNotContain("image", types);
        foreach (var essential in new[] { "style-sheet", "script", "font", "media", "document", "popup", "raw" })
        {
            Assert.Contains(essential, types);
        }

        Assert.False(HasResourceType(rules[1]));
    }

    [Fact]
    public void TrackerListCoversEveryHostAndPathWithEscapedDots()
    {
        var rules = Parse(ContentRules.BlockTrackers);
        Assert.Equal(TrackerList.Hosts.Count + (TrackerList.MailerHosts.Count * 6) + TrackerList.Paths.Count, rules.Count);
        foreach (var filter in Filters(rules))
        {
            Assert.StartsWith("^https?://", filter, StringComparison.Ordinal);
            var bare = filter.Replace("\\.", string.Empty, StringComparison.Ordinal).Replace(".*", string.Empty, StringComparison.Ordinal);
            Assert.False(bare.Contains('.', StringComparison.Ordinal), $"unescaped dot in {filter}");
        }

        foreach (var rule in rules.TakeLast(TrackerList.Paths.Count))
        {
            var types = rule.GetProperty("trigger").GetProperty("resource-type").EnumerateArray().Select(item => item.GetString()).ToList();
            Assert.Equal(["image"], types);
        }
    }

    [Fact]
    public void ListsDependOnTheModeAndAlwaysIncludeTrackers()
    {
        Assert.Equal([ContentRules.BlockAllId, ContentRules.BlockTrackersId], ContentRules.Lists(RemoteContent.Blocked).Select(list => list.Id));
        Assert.Equal(
            [ContentRules.BlockExceptImagesId, ContentRules.BlockTrackersId],
            ContentRules.Lists(RemoteContent.ImagesAllowed).Select(list => list.Id));
        Assert.Equal([ContentRules.BlockAllId], ContentRules.Lists(RemoteContent.Blocked, blockTrackers: false).Select(list => list.Id));
    }

    [Fact]
    public void KnownTrackersAreRecognisedBySuffixNotSubstring()
    {
        Assert.True(TrackerList.IsTracker("https://abc.list-manage.com/track/open.php?u=1"));
        Assert.True(TrackerList.IsTracker("http://mandrillapp.com/track/open.php?u=1"));
        Assert.False(TrackerList.IsTracker("http://mandrillapp.com/x.png"));
        Assert.True(TrackerList.IsTracker("https://email.mailgun.org/o/abc123"));
        Assert.False(TrackerList.IsTracker("https://img.mailgun.org/c/hero.png"));
        Assert.True(TrackerList.IsTracker("https://pixel.mailtrack.io/anything.png"));
        Assert.True(TrackerList.IsTracker("//click.sendgrid.net/wf/open?upn=1"));
        Assert.True(TrackerList.IsTracker("https://shop.example/wf/open?id=1"));
        Assert.False(TrackerList.IsTracker("https://notlist-manage.com/logo.png"));
        Assert.False(TrackerList.IsTracker("https://cdn.example.com/logo.png"));
        Assert.False(TrackerList.IsTracker("https://evil.test/?u=list-manage.com"));
        Assert.False(TrackerList.IsTracker("data:image/gif;base64,AAAA"));
        Assert.False(TrackerList.IsTracker("cid:logo"));
    }

    [Fact]
    public void DeclaredPixelsLoseTheirSource()
    {
        const string html = "<img src=\"https://cdn.example.com/p.png\" width=\"1\" height=\"1\">"
            + "<img src='https://cdn.example.com/q.png' style=\"width: 0px; height:0\">"
            + "<img src=\"https://cdn.example.com/photo.png\" width=\"600\">"
            + "<img src=\"https://a.list-manage.com/track/open.php\" width=\"40\">"
            + "<img src=\"cid:logo\" width=\"1\">";
        var result = TrackerList.Neutralize(html);
        Assert.Equal(3, result.Count);
        Assert.DoesNotContain("p.png", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("q.png", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("list-manage", result.Html, StringComparison.Ordinal);
        Assert.Contains("photo.png", result.Html, StringComparison.Ordinal);
        Assert.Contains("cid:logo", result.Html, StringComparison.Ordinal);
        Assert.Contains(TrackerList.BlankImage, result.Html, StringComparison.Ordinal);
    }
}
