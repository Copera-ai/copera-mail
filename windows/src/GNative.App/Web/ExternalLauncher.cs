using Windows.System;

namespace GNative.App.Web;

/// <summary>Opens an address the navigation policy already approved (http, https, tel) in the default app.</summary>
internal static class ExternalLauncher
{
    public static void Open(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "tel")
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
    }
}
