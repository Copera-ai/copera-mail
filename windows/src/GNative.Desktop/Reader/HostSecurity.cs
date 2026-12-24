using GNative.Core.Web;

namespace GNative.Desktop.Reader;

/// <summary>Policies of the app's own pages (the conversation page and the composer page). Message documents use <see cref="ContentSecurity"/>.</summary>
public static class HostSecurity
{
    /// <summary>The origin of the app's pages: <c>x-gn://app</c>.</summary>
    public static string Origin => $"{GNScheme.Name}://{GNScheme.Host}";

    /// <summary>CSP of the app's own conversation page: our nonce script, message frames from our host, nothing else.</summary>
    public static string HostPageCsp(string nonce)
    {
        ArgumentNullException.ThrowIfNull(nonce);
        return $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'unsafe-inline'; frame-src {Origin}; " +
            "img-src data:; connect-src 'none'; form-action 'none'; base-uri 'none'";
    }

    /// <summary>
    /// CSP of the composer page (the same policy as the page's own meta tag). The editor holds quoted mail from strangers: the page
    /// can run no script of its own, so an event-handler attribute in a quote never runs. The editor scripts are injected by the
    /// host (<c>ExecuteScriptAsync</c> is not subject to the page's CSP).
    /// </summary>
    public const string ComposerPageCsp = "default-src 'none'; img-src data: cid:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'";
}
