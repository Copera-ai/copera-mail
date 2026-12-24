using System.Text.RegularExpressions;

namespace GNative.Core.Web;

/// <summary>
/// Inline images (<c>cid:</c>): the HTML points to <c>cid:&lt;Content-ID&gt;</c>; each reference becomes a URL of our
/// scheme, which the scheme handler serves from the inline parts of the message itself.
/// It rewrites only where a URL can be: <c>src</c>, <c>background</c>, <c>poster</c>, <c>srcset</c>, <c>url(…)</c> in
/// <c>style</c> attributes and in <c>&lt;style&gt;</c> blocks. A "cid:123" in running text is left alone.
/// </summary>
public static partial class CidRewriter
{
    /// <summary>
    /// <paramref name="toUrl"/> receives the Content-ID (without <c>cid:</c>, decoded) and returns the new URL, or
    /// <c>null</c> when the message has no such part (the reference stays and the browser just does not load it).
    /// </summary>
    public static string Rewrite(string html, Func<string, string?> toUrl)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(toUrl);
        if (!html.Contains("cid:", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var result = HtmlAttributes.Replace(StartTag(), html, tag => RewriteTag(tag, toUrl));
        return HtmlAttributes.Replace(StyleBlock(), result, block =>
            HtmlAttributes.Replace(CssUrl(), block, text => RewriteCssUrl(text, toUrl)));
    }

    /// <summary>Content-IDs referenced by the HTML (decoded), in order, without repeats.</summary>
    public static IReadOnlyList<string> ReferencedContentIds(string html)
    {
        var found = new List<string>();
        _ = Rewrite(html, id =>
        {
            if (!found.Contains(id))
            {
                found.Add(id);
            }

            return null;
        });
        return found;
    }

    [GeneratedRegex("<[a-zA-Z][^>]*>", RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex StartTag();

    [GeneratedRegex("<style[^>]*>.*?</style>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex StyleBlock();

    [GeneratedRegex(@"url\(\s*(?:""([^""]*)""|'([^']*)'|([^)\s]*))\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex CssUrl();

    [GeneratedRegex(@"(?<![\w-])(src|background|poster|srcset|style)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex Attribute();

    private static string? ContentId(string reference)
    {
        var trimmed = WebText.TrimBlanksAndNewlines(reference);
        if (trimmed.Length <= 4 || !trimmed.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var raw = HtmlAttributes.DecodeEntities(trimmed[4..]);
        return WebText.PercentDecode(raw) ?? raw;
    }

    private static string? RewriteTag(string tag, Func<string, string?> toUrl)
    {
        if (!tag.Contains("cid:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return HtmlAttributes.Replace(Attribute(), tag, match =>
        {
            var name = match.Groups[1].Value.ToLowerInvariant();
            var quote = match.Groups[2].Success ? "\"" : "'";
            var valueGroup = match.Groups[2].Success ? match.Groups[2] : match.Groups[3];
            if (!valueGroup.Success)
            {
                return null;
            }

            var value = valueGroup.Value;
            var rewritten = name switch
            {
                "src" or "background" or "poster" => ContentId(value) is { } id ? toUrl(id) : null,
                "srcset" => RewriteSrcset(value, toUrl),
                _ => RewriteStyleValue(value, toUrl),
            };
            return rewritten is null ? null : $"{name}={quote}{rewritten}{quote}";
        });
    }

    private static string? RewriteSrcset(string value, Func<string, string?> toUrl)
    {
        var changed = false;
        var candidates = value.Split(',').Select(candidate =>
        {
            var trimmed = WebText.TrimBlanks(candidate);
            var split = trimmed.IndexOfAny([' ', '\t', '\n', '\r', '\f', '\v']);
            var first = split < 0 ? trimmed : trimmed[..split];
            var descriptor = split < 0 ? string.Empty : trimmed[(split + 1)..].TrimStart();
            if (first.Length == 0 || ContentId(first) is not { } id || toUrl(id) is not { } url)
            {
                return trimmed;
            }

            changed = true;
            return descriptor.Length == 0 ? url : url + " " + descriptor;
        }).ToList();
        return changed ? string.Join(", ", candidates) : null;
    }

    private static string? RewriteStyleValue(string value, Func<string, string?> toUrl)
    {
        var result = HtmlAttributes.Replace(CssUrl(), value, text => RewriteCssUrl(text, toUrl));
        return result == value ? null : result;
    }

    private static string? RewriteCssUrl(string text, Func<string, string?> toUrl)
    {
        var match = CssUrl().Match(text);
        if (!match.Success)
        {
            return null;
        }

        for (var group = 1; group <= 3; group++)
        {
            if (!match.Groups[group].Success)
            {
                continue;
            }

            return ContentId(match.Groups[group].Value) is { } id && toUrl(id) is { } url ? $"url({url})" : null;
        }

        return null;
    }
}
