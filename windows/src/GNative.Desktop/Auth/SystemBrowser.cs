using System.Diagnostics;

namespace GNative.Desktop.Auth;

/// <summary>Opens the Google consent page in the user's default browser. Passed to <c>GoogleSignIn.SignInAsync</c> as the opener.</summary>
public static class SystemBrowser
{
    /// <summary>Only web addresses are opened: the URL comes from the OAuth client's configuration, never from the network.</summary>
    public static bool IsOpenable(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp);
    }

    public static Task OpenAsync(Uri url)
    {
        if (!IsOpenable(url))
        {
            throw new ArgumentException("only http and https addresses are opened", nameof(url));
        }

        using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        return Task.CompletedTask;
    }
}
