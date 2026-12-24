using System.Text.RegularExpressions;

namespace GNative.Core.Web;

/// <summary>
/// Decides, for one network request of a message view, whether it must be cancelled. It evaluates the same
/// <see cref="ContentRules"/> the Mac app hands to WebKit, so both engines block the same things. The WebView2 host calls it
/// from <c>WebResourceRequested</c> (filter <c>*</c>) and answers a blocked request with an empty 403 response. A request of
/// the app scheme or a <c>data:</c> URL never matches (the rules only name network schemes).
/// </summary>
public sealed class RemoteRequestPolicy
{
    private readonly List<(Regex Filter, HashSet<string>? Types)> _rules;

    public RemoteRequestPolicy(RemoteContent remote, bool blockTrackers = true)
    {
        _rules = ContentRules.Rules(remote, blockTrackers)
            .Select(rule => (
                new Regex(rule.UrlFilter, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(WebText.RegexTimeoutMs)),
                rule.ResourceTypes is null ? null : new HashSet<string>(rule.ResourceTypes, StringComparer.Ordinal)))
            .ToList();
    }

    public bool ShouldBlock(string url, ResourceKind kind)
    {
        ArgumentNullException.ThrowIfNull(url);
        var type = RuleType(kind);
        foreach (var (filter, types) in _rules)
        {
            if ((types is null || types.Contains(type)) && filter.IsMatch(url))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The rule-list name of a resource type.</summary>
    public static string RuleType(ResourceKind kind) => kind switch
    {
        ResourceKind.Document => "document",
        ResourceKind.StyleSheet => "style-sheet",
        ResourceKind.Script => "script",
        ResourceKind.Font => "font",
        ResourceKind.Image => "image",
        ResourceKind.Raw => "raw",
        ResourceKind.SvgDocument => "svg-document",
        ResourceKind.Media => "media",
        ResourceKind.Popup => "popup",
        ResourceKind.Ping => "ping",
        ResourceKind.Fetch => "fetch",
        ResourceKind.WebSocket => "websocket",
        _ => "other",
    };
}
