namespace GNative.Core.Web;

/// <summary>What caused a navigation (mirrors WebKit's <c>WKNavigationType</c>, so the policy stays testable without a browser).</summary>
public enum NavigationKind
{
    LinkActivated,
    FormSubmitted,
    BackForward,
    Reload,
    FormResubmitted,

    /// <summary>Initial loads and everything the user did not do (redirects, <c>&lt;meta refresh&gt;</c>, scripts).</summary>
    Other,
}

public enum NavigationAction
{
    /// <summary>Let the web view navigate (only our own documents and <c>about:blank</c>).</summary>
    Allow,
    Cancel,

    /// <summary>Cancel and open in the default app.</summary>
    OpenExternally,

    /// <summary>Cancel and hand the <c>mailto:</c> to the app (opens the composer).</summary>
    Mailto,
}

/// <summary>The answer of <see cref="NavigationPolicy"/>: an action and, for the last two, the URL.</summary>
public readonly record struct NavigationDecision(NavigationAction Action, string? Url = null)
{
    public static NavigationDecision Allow => new(NavigationAction.Allow);

    public static NavigationDecision Cancel => new(NavigationAction.Cancel);

    public static NavigationDecision OpenExternally(string url) => new(NavigationAction.OpenExternally, url);

    public static NavigationDecision Mailto(string url) => new(NavigationAction.Mailto, url);
}

/// <summary>
/// Nothing really navigates inside the message view: links go to the browser, <c>mailto:</c> to the composer, the rest is
/// cancelled.
/// </summary>
public static class NavigationPolicy
{
    /// <summary>Lower-case scheme of a URL, <c>null</c> when there is none or it is malformed.</summary>
    public static string? Scheme(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var trimmed = WebText.TrimBlanks(url);
        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return null;
        }

        var scheme = trimmed[..colon];
        if (scheme.Length == 0 || !char.IsAsciiLetter(scheme[0])
            || !scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
        {
            return null;
        }

        return scheme.ToLowerInvariant();
    }

    public static NavigationDecision Decide(string url, NavigationKind kind)
    {
        ArgumentNullException.ThrowIfNull(url);
        var trimmed = WebText.TrimBlanks(url);
        switch (Scheme(url), kind)
        {
            case (GNScheme.Name, NavigationKind.Other):
                // Only documents; an attachment or asset never becomes a page, and a link cannot send the user elsewhere.
                return GNScheme.Parse(trimmed) is ThreadRoute or MessageRoute ? NavigationDecision.Allow : NavigationDecision.Cancel;
            case ("about", NavigationKind.Other) when trimmed.Equals("about:blank", StringComparison.OrdinalIgnoreCase):
                return NavigationDecision.Allow;
            case ("http" or "https" or "tel", NavigationKind.LinkActivated):
                return NavigationDecision.OpenExternally(trimmed);
            case ("mailto", NavigationKind.LinkActivated):
                return NavigationDecision.Mailto(trimmed);
            default:
                return NavigationDecision.Cancel;
        }
    }
}
