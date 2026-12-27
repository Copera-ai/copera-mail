using Microsoft.Web.WebView2.Core;

namespace GNative.App.Web;

/// <summary>
/// The one WebView2 environment of the app: its data lives in <c>%LOCALAPPDATA%\Copera Mail Data\WebView2</c> (never in the install folder).
/// The app origin is <c>https://gn.invalid</c>, see <see cref="WebOrigin"/>.
/// </summary>
internal static class WebEnvironment
{
    private static Task<CoreWebView2Environment>? _environment;

    /// <summary>Test hook: the harness runs in its own folder so it never joins another app's browser process.</summary>
    internal static string? DataFolderOverride { get; set; }

    public static string DataFolder => DataFolderOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Copera Mail Data", "WebView2");

    public static Task<CoreWebView2Environment> GetAsync() => _environment ??= CreateAsync();

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        Directory.CreateDirectory(DataFolder);
        return await CoreWebView2Environment.CreateWithOptionsAsync(null, DataFolder, new CoreWebView2EnvironmentOptions());
    }
}
