using System.Text.Json;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>
/// Runs <c>shared/vectors/web*.json</c>, the cases the Mac and Windows engines must agree on. Every case was taken from an
/// assertion of the Swift GNWeb tests, so the Swift suite already proves the Mac side.
/// </summary>
public sealed class VectorTests
{
    private static GNRoute? ToRoute(JsonElement route) => route.GetProperty("kind").GetString() switch
    {
        "thread" => new ThreadRoute(route.GetProperty("generation").GetInt32()),
        "message" => new MessageRoute(route.GetProperty("generation").GetInt32(), route.GetProperty("index").GetInt32()),
        "cid" => new CidRoute(route.GetProperty("generation").GetInt32(), route.GetProperty("index").GetInt32(), route.GetProperty("contentId").GetString()!),
        "asset" => new AssetRoute(route.GetProperty("name").GetString()!),
        _ => null,
    };

    [Fact]
    public void SchemeBuildAndParse()
    {
        var vectors = WebVectors.Load("web-scheme.json");
        foreach (var item in vectors.GetProperty("build").EnumerateArray())
        {
            var generation = item.GetProperty("generation").GetInt32();
            var index = item.GetProperty("index").GetInt32();
            var url = item.GetProperty("kind").GetString() == "message"
                ? GNScheme.MessageUrl(generation, index, item.GetProperty("revision").GetInt32())
                : GNScheme.CidUrl(generation, index, item.GetProperty("contentId").GetString()!);
            Assert.Equal(item.GetProperty("url").GetString(), url);
        }

        foreach (var item in vectors.GetProperty("routes").EnumerateArray())
        {
            Assert.Equal(ToRoute(item.GetProperty("route")), GNScheme.Parse(item.GetProperty("url").GetString()!));
        }

        foreach (var url in vectors.GetProperty("invalid").EnumerateArray())
        {
            Assert.Null(GNScheme.Parse(url.GetString()!));
        }

        foreach (var id in vectors.GetProperty("cidRoundTrip").EnumerateArray())
        {
            Assert.Equal(new CidRoute(1, 2, id.GetString()!), GNScheme.Parse(GNScheme.CidUrl(1, 2, id.GetString()!)));
        }
    }

    [Fact]
    public void NavigationDecisions()
    {
        var vectors = WebVectors.Load("web-navigation.json");
        foreach (var item in vectors.GetProperty("decisions").EnumerateArray())
        {
            var kind = Enum.Parse<NavigationKind>(item.GetProperty("kind").GetString()!, ignoreCase: true);
            var url = item.GetProperty("url").GetString()!;
            var expectedAction = Enum.Parse<NavigationAction>(item.GetProperty("action").GetString()!, ignoreCase: true);
            var expectedTarget = item.TryGetProperty("target", out var target) ? target.GetString() : null;
            Assert.Equal(new NavigationDecision(expectedAction, expectedTarget), NavigationPolicy.Decide(url, kind));
        }

        foreach (var item in vectors.GetProperty("schemes").EnumerateArray())
        {
            var expected = item.GetProperty("scheme").ValueKind == JsonValueKind.Null ? null : item.GetProperty("scheme").GetString();
            Assert.Equal(expected, NavigationPolicy.Scheme(item.GetProperty("url").GetString()!));
        }
    }

    [Fact]
    public void Trackers()
    {
        var vectors = WebVectors.Load("web-trackers.json");
        foreach (var url in vectors.GetProperty("tracker").EnumerateArray())
        {
            Assert.True(TrackerList.IsTracker(url.GetString()!), url.GetString());
        }

        foreach (var url in vectors.GetProperty("notTracker").EnumerateArray())
        {
            Assert.False(TrackerList.IsTracker(url.GetString()!), url.GetString());
        }

        var neutralize = vectors.GetProperty("neutralize");
        var result = TrackerList.Neutralize(neutralize.GetProperty("html").GetString()!);
        Assert.Equal(neutralize.GetProperty("count").GetInt32(), result.Count);
        foreach (var text in neutralize.GetProperty("removed").EnumerateArray())
        {
            Assert.DoesNotContain(text.GetString()!, result.Html, StringComparison.Ordinal);
        }

        foreach (var text in neutralize.GetProperty("kept").EnumerateArray())
        {
            Assert.Contains(text.GetString()!, result.Html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CidRewrite()
    {
        var vectors = WebVectors.Load("web-cid.json");
        var known = vectors.GetProperty("known").EnumerateArray().Select(item => item.GetString()!).ToHashSet(StringComparer.Ordinal);
        string? Map(string id) => known.Contains(id) ? "x-gn://app/c/" + id.Replace(" ", "%20", StringComparison.Ordinal) : null;
        foreach (var item in vectors.GetProperty("cases").EnumerateArray())
        {
            Assert.Equal(item.GetProperty("expected").GetString(), CidRewriter.Rewrite(item.GetProperty("html").GetString()!, Map));
        }

        var referenced = vectors.GetProperty("referenced");
        Assert.Equal(
            referenced.GetProperty("ids").EnumerateArray().Select(item => item.GetString()!).ToArray(),
            CidRewriter.ReferencedContentIds(referenced.GetProperty("html").GetString()!).ToArray());
    }

    [Fact]
    public void SecurityHeadersAndRemoteMode()
    {
        var vectors = WebVectors.Load("web-csp.json");
        Assert.Equal(vectors.GetProperty("messageCSP").GetProperty("blocked").GetString(), ContentSecurity.MessageCsp(RemoteContent.Blocked));
        Assert.Equal(vectors.GetProperty("messageCSP").GetProperty("imagesAllowed").GetString(), ContentSecurity.MessageCsp(RemoteContent.ImagesAllowed));
        Assert.Equal(vectors.GetProperty("resourceCSP").GetString(), ContentSecurity.ResourceCsp);
        var headers = ContentSecurity.CommonHeaders();
        foreach (var header in vectors.GetProperty("commonHeaders").EnumerateObject())
        {
            Assert.Equal(header.Value.GetString(), headers[header.Name]);
        }

        Assert.Equal(vectors.GetProperty("commonHeaders").EnumerateObject().Count(), headers.Count);
        foreach (var item in vectors.GetProperty("remoteMode").EnumerateArray())
        {
            var labels = item.GetProperty("labelIds").EnumerateArray().Select(label => label.GetString()!).ToList();
            var mailbox = item.GetProperty("mailbox").ValueKind == JsonValueKind.Null ? null : item.GetProperty("mailbox").GetString();
            var expected = Enum.Parse<RemoteContent>(item.GetProperty("mode").GetString()!, ignoreCase: true);
            Assert.Equal(expected, RemoteContentPolicy.Mode(labels, mailbox, item.GetProperty("prevent").GetBoolean()));
        }
    }
}
