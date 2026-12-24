using GNative.Core.Web;

namespace GNative.App.Web;

/// <summary>
/// The pages and message frames are served from <c>https://gn.invalid</c> (WIN-02: the custom <c>x-gn</c> scheme registration does not work through the
/// WinUI 3 WebView2 projection, confirmed on the test machine for WIN-18). Everything above the web view still speaks <c>x-gn://app</c>
/// (Core.Web's routes, CSP and documents); this type is the one place that translates, at the boundary of <see cref="WebSurface"/>.
/// </summary>
internal static class WebOrigin
{
    /// <summary>The origin the web view sees. <c>.invalid</c> never resolves, so nothing leaks if a request ever escaped the interception.</summary>
    public const string Web = "https://gn.invalid";

    private static string App => $"{GNScheme.Name}://{GNScheme.Host}";

    /// <summary>An <c>x-gn://app/…</c> address as the web view must see it.</summary>
    public static string ToWeb(string url) => Rewrite(url, App, Web);

    /// <summary>What the web view reports (<c>https://gn.invalid/…</c>) as the <c>x-gn://app/…</c> address the Core.Web routes know.</summary>
    public static string ToApp(string url) => Rewrite(url, Web, App);

    public static bool IsWeb(string url) => url.StartsWith(Web, StringComparison.OrdinalIgnoreCase)
        && (url.Length == Web.Length || url[Web.Length] is '/' or '?' or '#');

    /// <summary>Headers and bodies that name the scheme (CSP sources, the frame address in the page script) name the web origin instead.</summary>
    public static string ToWebText(string text) => text
        .Replace(App, Web, StringComparison.Ordinal)
        .Replace(GNScheme.Name + ":", Web, StringComparison.Ordinal);

    private static string Rewrite(string url, string from, string to) =>
        url.StartsWith(from, StringComparison.OrdinalIgnoreCase) ? to + url[from.Length..] : url;
}
