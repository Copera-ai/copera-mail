namespace GNative.Core.Web;

/// <summary>A route of the app scheme.</summary>
public abstract record GNRoute
{
    private protected GNRoute()
    {
    }
}

/// <summary>Conversation document of generation <see cref="Generation"/>.</summary>
public sealed record ThreadRoute(int Generation) : GNRoute;

/// <summary>Document of message <see cref="Index"/> (what the web view loads).</summary>
public sealed record MessageRoute(int Generation, int Index) : GNRoute;

/// <summary>Inline <c>cid:</c> resource of message <see cref="Index"/>.</summary>
public sealed record CidRoute(int Generation, int Index, string ContentId) : GNRoute;

/// <summary>An app resource (a file of the bundle: scripts, styles, the composer page).</summary>
public sealed record AssetRoute(string Name) : GNRoute;

/// <summary>
/// The app scheme <c>x-gn://app/…</c> that serves message documents, their inline (<c>cid:</c>) resources and the app's own
/// assets.
/// <code>
/// x-gn://app/t/&lt;n&gt;                  conversation document of generation n
/// x-gn://app/t/&lt;n&gt;/m/&lt;i&gt;?r=&lt;rev&gt;    document of message i (what the web view loads)
/// x-gn://app/t/&lt;n&gt;/c/&lt;i&gt;/&lt;cid&gt;      inline cid: resource of message i
/// x-gn://app/r/&lt;name&gt;               app resources (assets)
/// </code>
/// Everything lives in one origin (<c>x-gn://app</c>). Pure functions: the WebView2 host (a custom scheme registration plus
/// <c>WebResourceRequested</c>) only forwards to <see cref="MessageResponder"/> and <see cref="AssetResponder"/>.
/// </summary>
public static class GNScheme
{
    public const string Name = "x-gn";
    public const string Host = "app";

    public static string MessageUrl(int generation, int index, int revision = 0) =>
        FormattableString.Invariant($"{Name}://{Host}/t/{generation}/m/{index}?r={revision}");

    public static string CidUrl(int generation, int index, string contentId)
    {
        ArgumentNullException.ThrowIfNull(contentId);
        return FormattableString.Invariant($"{Name}://{Host}/t/{generation}/c/{index}/{WebText.PercentEncodeSegment(contentId)}");
    }

    public static string AssetUrl(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return $"{Name}://{Host}/r/{WebText.PercentEncodeSegment(name)}";
    }

    /// <summary>
    /// Reads a URL of the scheme. <c>null</c> for anything else (other host, unknown path, malformed number). The query
    /// (<c>?r=…</c>) and the fragment only break caches and are ignored.
    /// </summary>
    public static GNRoute? Parse(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var prefix = $"{Name}://{Host}";
        var trimmed = WebText.TrimBlanks(url);
        if (trimmed.Length < prefix.Length || !trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var tail = trimmed[prefix.Length..];
        if (tail.Length > 0 && tail[0] is not ('/' or '?' or '#'))
        {
            return null;
        }

        var end = tail.IndexOfAny(['?', '#']);
        var path = end < 0 ? tail : tail[..end];
        if (!path.StartsWith('/'))
        {
            return null;
        }

        var segments = path[1..].Split('/');
        switch (segments.Length)
        {
            case 2 when segments[0] == "t":
                return Number(segments[1]) is { } thread ? new ThreadRoute(thread) : null;
            case 2 when segments[0] == "r":
                return segments[1].Length == 0 ? null : new AssetRoute(segments[1]);
            case 4 when segments[0] == "t" && segments[2] == "m":
                return Number(segments[1]) is { } generation && Number(segments[3]) is { } index ? new MessageRoute(generation, index) : null;
            case 5 when segments[0] == "t" && segments[2] == "c":
                if (Number(segments[1]) is not { } cidGeneration || Number(segments[3]) is not { } cidIndex
                    || WebText.PercentDecode(segments[4]) is not { Length: > 0 } contentId)
                {
                    return null;
                }

                return new CidRoute(cidGeneration, cidIndex, contentId);
            default:
                return null;
        }
    }

    private static int? Number(string text) =>
        text.Length is > 0 and <= 9 && text.All(char.IsAsciiDigit)
            ? int.Parse(text, System.Globalization.CultureInfo.InvariantCulture)
            : null;
}
