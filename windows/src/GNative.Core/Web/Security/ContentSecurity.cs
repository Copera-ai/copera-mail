using GNative.Core.Model;

namespace GNative.Core.Web;

/// <summary>Whether the message may load remote content.</summary>
public enum RemoteContent
{
    Blocked,

    /// <summary>"Load images": only remote images (still minus the known trackers).</summary>
    ImagesAllowed,
}

/// <summary>
/// Which remote-content mode a message starts in. Remote images load everywhere except in Spam; the user can turn that off
/// ("Prevent remote images from loading automatically") to block them in every mailbox.
/// </summary>
public static class RemoteContentPolicy
{
    /// <param name="labelIds">The Gmail label ids of the thread (<c>SPAM</c> marks Spam).</param>
    /// <param name="mailbox">The mailbox name the reader shows, a fallback when the label ids are not known.</param>
    /// <param name="preventRemoteImages">The Reading preference; on means blocked everywhere.</param>
    public static RemoteContent Mode(IEnumerable<string> labelIds, string? mailbox = null, bool preventRemoteImages = false) =>
        preventRemoteImages || IsSpam(labelIds, mailbox) ? RemoteContent.Blocked : RemoteContent.ImagesAllowed;

    public static bool IsSpam(IEnumerable<string> labelIds, string? mailbox = null)
    {
        ArgumentNullException.ThrowIfNull(labelIds);
        return labelIds.Contains(SystemLabel.Spam) || mailbox == "Spam";
    }
}

/// <summary>
/// Security headers of the responses of the <c>x-gn</c> scheme. Pure functions.
/// The CSP is one layer; the others are the request rules that cut <c>http(s)</c> at the network
/// (<see cref="RemoteRequestPolicy"/>) and the HTML clean-up of <see cref="MessageDocument"/>.
/// </summary>
public static class ContentSecurity
{
    /// <summary>
    /// CSP of a message document: no script, object, frame, form, <c>&lt;base&gt;</c> or connection. Images only from our
    /// scheme and <c>data:</c>, plus <c>http(s)</c> when remote images are allowed. Inline styles stay (mail needs them).
    /// </summary>
    public static string MessageCsp(RemoteContent remote)
    {
        var images = remote switch
        {
            RemoteContent.Blocked => $"img-src {GNScheme.Name}: data:",
            _ => $"img-src {GNScheme.Name}: data: https: http:",
        };
        return string.Join(
            "; ",
            "default-src 'none'",
            images,
            "style-src 'unsafe-inline'",
            "font-src data:",
            "script-src 'none'",
            "object-src 'none'",
            "frame-src 'none'",
            "child-src 'none'",
            "connect-src 'none'",
            "media-src 'none'",
            "manifest-src 'none'",
            "worker-src 'none'",
            "form-action 'none'",
            "base-uri 'none'",
            $"frame-ancestors {GNScheme.Name}:");
    }

    /// <summary>
    /// CSP of a resource (inline attachment): nothing runs or loads from it even if someone navigates straight to it (an SVG
    /// with <c>&lt;script&gt;</c>, for instance).
    /// </summary>
    public static string ResourceCsp => string.Join("; ", "default-src 'none'", "style-src 'unsafe-inline'", "img-src data:", "sandbox");

    public static IReadOnlyDictionary<string, string> CommonHeaders() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["X-Content-Type-Options"] = "nosniff",
        ["Referrer-Policy"] = "no-referrer",
        ["Cache-Control"] = "no-store",
        ["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=(), display-capture=()",
    };

    /// <summary>Sources of one directive of a CSP (<c>null</c> when the directive does not exist).</summary>
    internal static IReadOnlyList<string>? Directive(string name, string csp)
    {
        foreach (var part in csp.Split(';'))
        {
            var words = part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && words[0] == name)
            {
                return words[1..];
            }
        }

        return null;
    }
}
