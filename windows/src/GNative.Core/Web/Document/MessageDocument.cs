using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GNative.Core.Web;

/// <summary>
/// The HTML document of one message, ready for the web view: clean-up, <c>cid:</c> rewrite, tracker neutralising and the theme.
/// The security headers are added by the scheme handler.
/// </summary>
/// <param name="Html">The full document.</param>
/// <param name="Report">What was blocked.</param>
/// <param name="UsesPaper">The message is drawn on a light paper card in the dark theme (the reader offers "View in Dark").</param>
public sealed record MessageDocument(string Html, RemoteContentReport Report, bool UsesPaper = false)
{
    /// <param name="html">HTML body, or <c>null</c> to draw <paramref name="plainText"/>.</param>
    /// <param name="plainText">The text alternative.</param>
    /// <param name="inlineContentIds">Content-IDs of the inline parts the scheme handler can serve.</param>
    /// <param name="generation">The generation of the conversation document (see <see cref="GNScheme"/>).</param>
    /// <param name="index">The message index inside the conversation document.</param>
    /// <param name="appearance">Colours and mode.</param>
    /// <param name="preventTracking">Hide trackers and declared pixels (the default).</param>
    public static MessageDocument Build(
        string? html,
        string plainText,
        IReadOnlySet<string>? inlineContentIds,
        int generation,
        int index,
        MessageAppearance appearance,
        bool preventTracking = true)
    {
        ArgumentNullException.ThrowIfNull(plainText);
        ArgumentNullException.ThrowIfNull(appearance);
        try
        {
            return BuildCore(html, plainText, inlineContentIds ?? new HashSet<string>(), generation, index, appearance, preventTracking);
        }
        catch (RegexMatchTimeoutException)
        {
            // Hostile HTML that defeats the clean-up in the time allowed: show the plain-text alternative instead.
            return BuildCore(null, plainText, new HashSet<string>(), generation, index, appearance, preventTracking);
        }
    }

    public static MessageDocument Build(string? html, string plainText, int generation, int index, MessageAppearance appearance) =>
        Build(html, plainText, null, generation, index, appearance);

    private static MessageDocument BuildCore(
        string? html, string plainText, IReadOnlySet<string> inline, int generation, int index, MessageAppearance appearance, bool preventTracking)
    {
        var body = html is null ? HtmlCleaner.PlainTextToHtml(plainText) : HtmlCleaner.Clean(BodyHoist.Hoist(html));
        body = CidRewriter.Rewrite(body, id => inline.Contains(id) ? GNScheme.CidUrl(generation, index, id) : null);
        var report = RemoteContentScanner.Scan(body);
        if (preventTracking)
        {
            body = TrackerList.Neutralize(body).Html;
        }
        else
        {
            // Not hiding trackers: they count as ordinary remote images.
            report = new RemoteContentReport(report.RemoteImageCount + report.BlockedTrackers.Count, []);
        }

        var theme = html is null ? new MessageTheme(appearance) : MessageTheme.Choose(ref body, appearance);
        var styled = MessageStyle.Css(appearance, theme.Paper);
        var document = new StringBuilder()
            .Append("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<meta name=\"color-scheme\" content=\"").Append(appearance.IsDark ? "dark" : "light").Append("\"><style>").Append(styled)
            .Append("</style></head><body><div class=\"gn-body\">").Append(body).Append("</div></body></html>")
            .ToString();
        return new MessageDocument(document, report, theme.Paper);
    }
}

/// <summary>How one message is drawn in the current theme.</summary>
internal readonly struct MessageTheme
{
    public const string PaperText = "#1d1d1f";

    public MessageTheme(MessageAppearance appearance)
    {
        Paper = appearance.IsDark && appearance.DarkMode == MessageDarkMode.AlwaysLight;
    }

    /// <summary>A light card at normal brightness instead of the app's dark background.</summary>
    public bool Paper { get; }

    /// <summary>Repairs the contrast of <paramref name="body"/> for the theme it ends up on and decides that theme.</summary>
    public static MessageTheme Choose(ref string body, MessageAppearance appearance)
    {
        var fallbackBackground = appearance.IsDark ? "#16181D" : "#FFFFFF";
        var pageText = Color(appearance.TextHex);
        var theme = new MessageTheme(appearance);
        if (theme.Paper)
        {
            body = ContrastRepair.Repair(body, Color("#FFFFFF"), Color(PaperText)).Html;
        }
        else
        {
            var page = Color(appearance.BackgroundHex ?? fallbackBackground);
            if (appearance.IsDark)
            {
                body = DarkAdaptation.Adapt(body, page);
            }

            body = ContrastRepair.Repair(body, page, pageText).Html;
        }

        return theme;
    }

    private static RgbColor Color(string hex) =>
        CssColorParser.Parse(hex) is { Kind: ParsedColorKind.Solid } solid ? solid.Color : new RgbColor(0, 0, 0);
}

internal static class MessageStyle
{
    /// <summary>Windows UI font first, then the generic fallbacks.</summary>
    public const string BodyFont = "\"Segoe UI Variable Text\", \"Segoe UI\", system-ui, sans-serif";

    public const string MonoFont = "ui-monospace, \"Cascadia Mono\", Consolas, monospace";

    public static string Css(MessageAppearance appearance, bool paper)
    {
        var text = paper ? MessageTheme.PaperText : appearance.TextHex;
        var secondary = paper ? "#6e6e73" : appearance.SecondaryTextHex;
        var link = paper ? "#0a64d6" : appearance.LinkHex;
        var rule = paper ? "#d2d2d7" : appearance.RuleHex;
        var code = paper ? "#f2f2f4" : appearance.CodeBackgroundHex;

        // No filter or overlay: a message is drawn at normal brightness, on the dark theme or on a light paper card.
        var page = paper ? "#ffffff" : appearance.BackgroundHex ?? (appearance.IsDark ? "#16181D" : "#FFFFFF");
        var scheme = paper ? "light" : appearance.IsDark ? "dark" : "light";
        var size = appearance.FontSize.ToString(CultureInfo.InvariantCulture);
        return string.Join(
            "\n",
            $":root {{ color-scheme: {scheme}; --gn-page-bg: {page}; }}",
            $"html {{ background: {(paper ? "#ffffff" : "transparent")}; }}",
            $"body {{ margin: 0; padding: 0; background: transparent; color: {text}; font: {size}px/1.5 {BodyFont}; overflow-wrap: break-word; }}",
            $".gn-body {{ display: flow-root; {(paper ? "background: #ffffff; padding: 12px 14px; border-radius: 8px;" : string.Empty)} }}",
            ".gn-body img, .gn-body video { max-width: 100%; height: auto; }",
            ".gn-body table { max-width: 100%; }",
            ".gn-body td, .gn-body th { overflow-wrap: normal; word-break: normal; }",
            ".gn-body td img, .gn-body th img { max-width: none; }",
            $"a {{ color: {link}; text-decoration: none; }} a:hover {{ text-decoration: underline; }}",
            $"blockquote {{ margin: 8px 0; padding: 0 0 0 12px; border-left: 2px solid {rule}; color: {secondary}; }}",
            $"pre, code {{ font-family: {MonoFont}; font-size: 12.5px; background: {code}; border-radius: 4px; }}",
            "pre { padding: 8px 10px; overflow-x: auto; } code { padding: 1px 4px; }",
            $"hr {{ border: 0; border-top: 1px solid {rule}; }}");
    }
}
