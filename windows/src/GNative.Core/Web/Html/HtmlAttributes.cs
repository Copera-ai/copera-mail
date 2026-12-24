using System.Text;
using System.Text.RegularExpressions;

namespace GNative.Core.Web;

/// <summary>
/// Small helpers over tag text. Not an HTML parser: they only read and rewrite attributes of one tag and walk the tags
/// of a string, which is all the clean-up and the <c>cid:</c> rewrite need (the CSP is the real wall).
/// </summary>
internal static partial class HtmlAttributes
{
    private const string AttributePattern = @"(?<![\w-])NAME\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(WebText.RegexTimeoutMs);

    private static Match Find(string name, string tag) =>
        Regex.Match(tag, AttributePattern.Replace("NAME", Regex.Escape(name), StringComparison.Ordinal), Options, Timeout);

    public static string? Value(string name, string tag)
    {
        var match = Find(name, tag);
        if (!match.Success)
        {
            return null;
        }

        for (var group = 1; group <= 3; group++)
        {
            if (match.Groups[group].Success)
            {
                return match.Groups[group].Value;
            }
        }

        return null;
    }

    public static string Setting(string name, string value, string tag)
    {
        var escaped = value.Replace("\"", "&quot;", StringComparison.Ordinal);
        var replacement = $"{name}=\"{escaped}\"";
        var match = Find(name, tag);
        if (match.Success)
        {
            return string.Concat(tag.AsSpan(0, match.Index), replacement, tag.AsSpan(match.Index + match.Length));
        }

        var close = tag.LastIndexOf('>');
        if (close < 0)
        {
            return tag;
        }

        var insertion = close > 0 && tag[close - 1] == '/' ? close - 1 : close;
        return tag.Insert(insertion, " " + replacement);
    }

    public static string Removing(string name, string tag)
    {
        var match = Find(name, tag);
        return match.Success ? tag.Remove(match.Index, match.Length) : tag;
    }

    /// <summary>Rewrites every start tag <c>&lt;name …&gt;</c> through <paramref name="transform"/> (<c>null</c> keeps the tag).</summary>
    public static string ReplaceTags(string name, string html, Func<string, string?> transform)
    {
        var pattern = "<" + Regex.Escape(name) + @"(?=[\s/>])[^>]*>";
        return ReplaceMatches(Regex.Matches(html, pattern, Options, Timeout), html, match => transform(match.Value));
    }

    /// <summary>Replaces every match of <paramref name="expression"/> by what <paramref name="transform"/> returns for its text (<c>null</c> keeps it).</summary>
    public static string Replace(Regex expression, string text, Func<string, string?> transform) =>
        Replace(expression, text, match => transform(match.Value));

    public static string Replace(Regex expression, string text, Func<Match, string?> transform) =>
        ReplaceMatches(expression.Matches(text), text, transform);

    private static string ReplaceMatches(MatchCollection matches, string text, Func<Match, string?> transform)
    {
        if (matches.Count == 0)
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        var cursor = 0;
        foreach (Match match in matches)
        {
            result.Append(text, cursor, match.Index - cursor);
            result.Append(transform(match) ?? match.Value);
            cursor = match.Index + match.Length;
        }

        result.Append(text, cursor, text.Length - cursor);
        return result.ToString();
    }

    /// <summary>Decodes the entities that show up in URLs inside attributes (the five named ones and the numeric ones).</summary>
    public static string DecodeEntities(string text)
    {
        if (!text.Contains('&', StringComparison.Ordinal))
        {
            return text;
        }

        return Replace(EntityPattern(), text, entity =>
        {
            var body = entity[1..^1];
            switch (body)
            {
                case "amp": return "&";
                case "lt": return "<";
                case "gt": return ">";
                case "quot": return "\"";
                case "apos": return "'";
            }

            var digits = body[1..];
            var hex = digits[0] is 'x' or 'X';
            var parsed = uint.TryParse(
                hex ? digits.AsSpan(1) : digits.AsSpan(),
                hex ? System.Globalization.NumberStyles.AllowHexSpecifier : System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var code);
            return parsed && code <= int.MaxValue && Rune.IsValid((int)code) ? new Rune((int)code).ToString() : null;
        });
    }

    [GeneratedRegex("&(#[xX][0-9a-fA-F]+|#[0-9]+|amp|lt|gt|quot|apos);", RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex EntityPattern();
}
