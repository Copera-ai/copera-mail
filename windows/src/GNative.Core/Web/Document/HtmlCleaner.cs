using System.Text.RegularExpressions;

namespace GNative.Core.Web;

/// <summary>
/// Defensive clean-up of mail HTML. The CSP is the real defence (page scripts never run); this removes what has no reason to
/// be in a mail view.
/// </summary>
internal static partial class HtmlCleaner
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;

    private static readonly string[] BlockTags = ["script", "iframe", "object", "frame", "frameset", "noscript", "title", "applet"];

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(WebText.RegexTimeoutMs);

    [GeneratedRegex(
        @"</?(?:base|link|meta|embed|form|input|button|textarea|select|html|head|body)\b[^>]*>|<!doctype[^>]*>|<!--.*?-->",
        Options, WebText.RegexTimeoutMs)]
    private static partial Regex Singles();

    [GeneratedRegex(@"\s+on[a-z]+\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+)", Options, WebText.RegexTimeoutMs)]
    private static partial Regex Handlers();

    [GeneratedRegex(
        @"(href|src|action|formaction|xlink:href)\s*=\s*(?:""\s*(?:javascript|vbscript):[^""]*""|'\s*(?:javascript|vbscript):[^']*')",
        Options, WebText.RegexTimeoutMs)]
    private static partial Regex ScriptUrls();

    [GeneratedRegex(@"https?://[^\s<>""]+[^\s<>"".,;:!?)]", Options, WebText.RegexTimeoutMs)]
    private static partial Regex LinkPattern();

    public static string Clean(string html)
    {
        var text = html;
        foreach (var tag in BlockTags)
        {
            text = Regex.Replace(text, "<" + tag + @"\b[^>]*>.*?</" + tag + @"\s*>", string.Empty, Options, Timeout);
        }

        text = Singles().Replace(text, string.Empty);
        text = Handlers().Replace(text, string.Empty);
        return ScriptUrls().Replace(text, "${1}=\"#\"");
    }

    /// <summary>Plain text as HTML: escaped, links made clickable, line breaks kept.</summary>
    public static string PlainTextToHtml(string text)
    {
        var escaped = WebText.Escape(text);
        var linked = LinkPattern().Replace(escaped, "<a href=\"$0\">$0</a>");
        return $"<div style=\"white-space: pre-wrap\">{linked}</div>";
    }
}

/// <summary>What the HTML would load from the network.</summary>
internal static partial class RemoteContentScanner
{
    [GeneratedRegex(@"<img(?=[\s/>])[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex ImageTag();

    [GeneratedRegex(@"url\(\s*[""']?((?:https?:)?//[^)""'\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex CssUrl();

    public static RemoteContentReport Scan(string html)
    {
        var urls = new List<(string Url, bool Tiny)>();
        foreach (Match match in ImageTag().Matches(html))
        {
            var tag = match.Value;
            if (HtmlAttributes.Value("src", tag) is { } source && TrackerList.IsRemote(source))
            {
                urls.Add((source, TrackerList.DeclaresTinySize(tag)));
            }
        }

        foreach (Match match in CssUrl().Matches(html))
        {
            urls.Add((match.Groups[1].Value, false));
        }

        var trackers = new List<string>();
        var images = 0;
        foreach (var (url, tiny) in urls)
        {
            var decoded = HtmlAttributes.DecodeEntities(url);
            if (TrackerList.IsTracker(decoded) || tiny)
            {
                var host = TrackerList.RemoteParts(decoded)?.Host ?? decoded;
                if (!trackers.Contains(host))
                {
                    trackers.Add(host);
                }
            }
            else
            {
                images++;
            }
        }

        return new RemoteContentReport(images, trackers);
    }
}

/// <summary>Moves the colours of the body tag (bgcolor, text, style) to a div, because the clean-up drops the body tag.</summary>
internal static partial class BodyHoist
{
    [GeneratedRegex(@"</body\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex Closing();

    public static string Hoist(string html)
    {
        var hoisted = false;
        var result = HtmlAttributes.ReplaceTags("body", html, tag =>
        {
            var declarations = new List<string>();
            if (HtmlAttributes.Value("style", tag) is { } style)
            {
                declarations.Add(style);
            }

            if (HtmlAttributes.Value("bgcolor", tag) is { } background)
            {
                declarations.Add("background-color:" + background);
            }

            if (HtmlAttributes.Value("text", tag) is { } text)
            {
                declarations.Add("color:" + text);
            }

            if (declarations.Count == 0)
            {
                return null;
            }

            hoisted = true;
            var joined = string.Join(';', declarations).Replace("\"", "&quot;", StringComparison.Ordinal);
            return $"<div style=\"{joined}\">";
        });
        return hoisted ? Closing().Replace(result, "</div>") : result;
    }
}
