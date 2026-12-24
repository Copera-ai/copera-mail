namespace GNative.Desktop.Settings;

/// <summary>Plain text to the HTML the store keeps, and back (for the list's one-line preview and the editors of signatures and templates).</summary>
public static class RichTextLite
{
    public static string Html(string plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        return string.Concat(plain.Split('\n').Select(line =>
        {
            var escaped = line.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
            return $"<div>{(escaped.Length == 0 ? "<br>" : escaped)}</div>";
        }));
    }

    public static string Plain(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var text = html.Replace("</div>", "\n", StringComparison.Ordinal).Replace("<br>", string.Empty, StringComparison.Ordinal)
            .Replace("<br/>", "\n", StringComparison.Ordinal).Replace("</p>", "\n", StringComparison.Ordinal);
        while (true)
        {
            var open = text.IndexOf('<', StringComparison.Ordinal);
            if (open < 0)
            {
                break;
            }

            var close = text.IndexOf('>', open);
            if (close < 0)
            {
                break;
            }

            text = text.Remove(open, close - open + 1);
        }

        return text.Replace("&lt;", "<", StringComparison.Ordinal).Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal).Trim();
    }

    /// <summary>The first line of a body, for the one-line detail of a list row.</summary>
    public static string FirstLine(string html) => Plain(html).Split('\n')[0];
}
