using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GNative.Core.Web;

/// <summary>Resource types the request rules distinguish (the names WebKit's content rule lists use).</summary>
public enum ResourceKind
{
    Document,
    StyleSheet,
    Script,
    Font,
    Image,
    Raw,
    SvgDocument,
    Media,
    Popup,
    Ping,
    Fetch,
    WebSocket,
    Other,
}

/// <summary>One rule: block a URL that matches <see cref="UrlFilter"/> (and, when given, only for these resource types).</summary>
public sealed record ContentRule(string UrlFilter, IReadOnlyList<string>? ResourceTypes);

/// <summary>
/// The rules that cut remote content at the network. The Mac app compiles them into <c>WKContentRuleList</c> JSON. WebView2 has
/// no such list, so the same rules are exposed as data (<see cref="Rules"/>) and evaluated by <see cref="RemoteRequestPolicy"/>
/// from the <c>WebResourceRequested</c> event; the JSON form is kept for parity and for the shared test vectors.
/// <list type="bullet">
/// <item><see cref="BlockAllRemote"/>: <c>http(s)</c>, <c>ws(s)</c> and <c>ftp</c>, any resource type. The default.</item>
/// <item><see cref="BlockRemoteExceptImages"/>: "Load images" mode; only images pass.</item>
/// <item><see cref="BlockTrackers"/>: known tracker hosts and open-pixel paths; applies together with either list.</item>
/// </list>
/// </summary>
public static class ContentRules
{
    public const string BlockAllId = "dev.christiancuri.gnative.web.remote.block-all.v1";
    public const string BlockExceptImagesId = "dev.christiancuri.gnative.web.remote.block-except-images.v1";
    public const string BlockTrackersId = "dev.christiancuri.gnative.web.remote.block-trackers.v1";

    /// <summary>Resource types "Load images" still blocks (everything but <c>image</c>).</summary>
    internal static readonly string[] NonImageTypes =
    [
        "document", "style-sheet", "script", "font", "raw", "svg-document", "media", "popup", "ping", "fetch", "websocket", "other",
    ];

    private static readonly string[] ImageOnly = ["image"];

    private static IReadOnlyList<ContentRule> OtherSchemes => [new("^wss?://", null), new("^ftp://", null)];

    public static IReadOnlyList<ContentRule> BlockAllRemoteRules => [new("^https?://", null), .. OtherSchemes];

    public static IReadOnlyList<ContentRule> BlockRemoteExceptImagesRules => [new("^https?://", NonImageTypes), .. OtherSchemes];

    /// <summary>Escapes a text for the regular-expression subset of the rules (only the dot needs it).</summary>
    internal static string EscapeFilter(string text) => text.Replace(".", "\\.", StringComparison.Ordinal);

    public static IReadOnlyList<ContentRule> BlockTrackersRules
    {
        get
        {
            var rules = new List<ContentRule>();
            foreach (var host in TrackerList.Hosts)
            {
                // The trailing "/" anchors the domain; "[^/]*" accepts subdomains.
                rules.Add(new ContentRule($"^https?://[^/]*{EscapeFilter(host)}/", null));
            }

            // Mailer platforms: only their open pixels. Content images on the same hosts must load.
            foreach (var host in TrackerList.MailerHosts)
            {
                foreach (var path in new[] { "o/", ".*/open", ".*pixel", "e/o/", "e2t/o/", "t/o/" })
                {
                    rules.Add(new ContentRule($"^https?://[^/]*{EscapeFilter(host)}/{path}", ImageOnly));
                }
            }

            foreach (var path in TrackerList.Paths)
            {
                var trimmed = path.StartsWith('/') ? path[1..] : path;
                rules.Add(new ContentRule($"^https?://[^/]+/.*{EscapeFilter(trimmed)}", ImageOnly));
            }

            return rules;
        }
    }

    public static string BlockAllRemote => Json(BlockAllRemoteRules);

    public static string BlockRemoteExceptImages => Json(BlockRemoteExceptImagesRules);

    public static string BlockTrackers => Json(BlockTrackersRules);

    /// <summary>The lists to install for a remote-content mode: (identifier, JSON) pairs.</summary>
    public static IReadOnlyList<(string Id, string Json)> Lists(RemoteContent remote, bool blockTrackers = true)
    {
        var lists = new List<(string Id, string Json)>
        {
            remote == RemoteContent.Blocked ? (BlockAllId, BlockAllRemote) : (BlockExceptImagesId, BlockRemoteExceptImages),
        };
        if (blockTrackers)
        {
            lists.Add((BlockTrackersId, BlockTrackers));
        }

        return lists;
    }

    /// <summary>The same lists as data, for <see cref="RemoteRequestPolicy"/>.</summary>
    public static IReadOnlyList<ContentRule> Rules(RemoteContent remote, bool blockTrackers = true)
    {
        var rules = new List<ContentRule>(remote == RemoteContent.Blocked ? BlockAllRemoteRules : BlockRemoteExceptImagesRules);
        if (blockTrackers)
        {
            rules.AddRange(BlockTrackersRules);
        }

        return rules;
    }

    /// <summary>Rule-list JSON: an array of <c>{"action":{"type":"block"},"trigger":{…}}</c> with sorted keys.</summary>
    private static string Json(IReadOnlyList<ContentRule> rules)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartArray();
            foreach (var rule in rules)
            {
                writer.WriteStartObject();
                writer.WriteStartObject("action");
                writer.WriteString("type", "block");
                writer.WriteEndObject();
                writer.WriteStartObject("trigger");
                if (rule.ResourceTypes is { } types)
                {
                    writer.WriteStartArray("resource-type");
                    foreach (var type in types)
                    {
                        writer.WriteStringValue(type);
                    }

                    writer.WriteEndArray();
                }

                writer.WriteString("url-filter", rule.UrlFilter);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
