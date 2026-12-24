namespace GNative.Core.Web;

/// <summary>
/// Protection against tracking ("Prevent tracking when viewing messages"). Two layers, independent of whether remote
/// images are allowed:
/// <list type="number">
/// <item>request rules (<see cref="ContentRules.BlockTrackers"/>) from the hosts and open-pixel paths below;</item>
/// <item>declared pixels (<see cref="Neutralize"/>): remote images that declare a width or height of 0 or 1 lose their
/// <c>src</c> before the browser sees them, whatever the URL.</item>
/// </list>
/// The list is the project's own work (same as the Mac app), written from the open-pixel formats that email platforms
/// document in their own manuals. No third-party list was copied. To add a provider, add a line to
/// <see cref="Hosts"/> and a test.
/// </summary>
public static class TrackerList
{
    /// <summary>Domains that only serve tracking: an image on any of them (or a subdomain) is blocked.</summary>
    public static IReadOnlyList<string> Hosts { get; } =
    [
        // Brevo, Intercom, Litmus, Return Path
        "sendibt1.com", "sendibt2.com", "sendibt3.com", "sendibm1.com", "emltrk.com", "litmus.com", "rpmx.net",
        // Personal open trackers (mail extensions)
        "mailtrack.io", "yesware.com", "mailfoogae.appspot.com", "getnotify.com", "bananatag.com", "sidekickopen.com",
    ];

    /// <summary>
    /// Mailer platforms. They track opens, but senders also host real content images and click-tracked links there, so only
    /// an open pixel on them is blocked (an open-pixel path, or a declared 1x1 image), never a content image.
    /// </summary>
    public static IReadOnlyList<string> MailerHosts { get; } =
    [
        // Mailchimp, Mandrill, SendGrid, Postmark, Mailgun
        "list-manage.com", "mailchimp.com", "mandrillapp.com", "sendgrid.net", "pstmrk.it", "mailgun.org",
        // HubSpot, Klaviyo, Customer.io, Constant Contact, Campaign Monitor, Intercom
        "hubspotemail.net", "hs-sites.com", "klaviyomail.com", "customeriomail.com", "rs6.net", "createsend.com", "intercom-mail.com",
    ];

    /// <summary>Path fragments of an open pixel on a mailer host (matched on the lower-cased path).</summary>
    public static IReadOnlyList<string> MailerPixelPaths { get; } = ["/o/", "/open", "pixel", "/e/o/", "/e2t/o/", "/t/o/"];

    /// <summary>Path fragments typical of an open pixel, on any server (images only).</summary>
    public static IReadOnlyList<string> Paths { get; } =
    [
        "/track/open", "/tracking/open", "/trk/open", "/wf/open", "/email/open", "/open.gif", "/pixel.gif", "/o.gif",
    ];

    /// <summary>A transparent 1 pixel GIF (the CSP allows <c>data:</c>): what a blocked image becomes.</summary>
    public const string BlankImage = "data:image/gif;base64,R0lGODlhAQABAAAAACw=";

    /// <summary>Is this URL a known tracker? Same criterion as the request rules (for tests and for the banner).</summary>
    public static bool IsTracker(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (RemoteParts(url) is not { } parts)
        {
            return false;
        }

        var host = parts.Host;
        if (Hosts.Any(entry => host == entry || host.EndsWith("." + entry, StringComparison.Ordinal)))
        {
            return true;
        }

        if (MailerHosts.Any(entry => host == entry || host.EndsWith("." + entry, StringComparison.Ordinal)))
        {
            var path = "/" + WebText.TrimChars(parts.Path, "/") + "/";
            if (MailerPixelPaths.Any(fragment => path.Contains(fragment, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return Paths.Any(entry => parts.Path.Contains(entry[1..], StringComparison.Ordinal));
    }

    /// <summary>Host and path of an <c>http(s)</c> or protocol-relative URL, lower-cased; <c>null</c> for anything else.</summary>
    internal static (string Host, string Path)? RemoteParts(string url)
    {
        var cleaned = WebText.TrimChars(url, "\"' \n\t").ToLowerInvariant();
        string rest;
        if (cleaned.StartsWith("https://", StringComparison.Ordinal))
        {
            rest = cleaned[8..];
        }
        else if (cleaned.StartsWith("http://", StringComparison.Ordinal))
        {
            rest = cleaned[7..];
        }
        else if (cleaned.StartsWith("//", StringComparison.Ordinal))
        {
            rest = cleaned[2..];
        }
        else
        {
            return null;
        }

        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        var host = slash < 0 ? rest : rest[..slash];
        var pathAndQuery = slash < 0 ? string.Empty : rest[(slash + 1)..];
        var at = host.LastIndexOf('@');
        if (at >= 0)
        {
            host = host[(at + 1)..];
        }

        var colon = host.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            host = host[..colon];
        }

        // The first non-empty piece between "?" and "#", as the Swift split does.
        var path = pathAndQuery.Split(['?', '#'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return host.Length == 0 ? null : (host, path);
    }

    internal static bool IsRemote(string source) => RemoteParts(source) is not null;

    /// <summary>Declared 0 or 1 pixel as a dimension (with or without <c>px</c>).</summary>
    internal static bool IsTinyDimension(string value)
    {
        var trimmed = WebText.TrimBlanks(value);
        var number = trimmed.EndsWith("px", StringComparison.Ordinal) ? WebText.TrimBlanks(trimmed[..^2]) : trimmed;
        return WebText.ParseDouble(number) is { } parsed && parsed <= 1;
    }

    /// <summary>Does this <c>&lt;img&gt;</c> tag declare 0 or 1 pixel of width or height (attribute or inline style)?</summary>
    internal static bool DeclaresTinySize(string tag)
    {
        foreach (var name in new[] { "width", "height" })
        {
            if (HtmlAttributes.Value(name, tag) is { } value && IsTinyDimension(value))
            {
                return true;
            }
        }

        if (HtmlAttributes.Value("style", tag) is { } style)
        {
            foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var colon = declaration.IndexOf(':', StringComparison.Ordinal);

                // Swift's split drops empty pieces, so a missing name or value leaves fewer than two parts.
                if (colon <= 0 || colon == declaration.Length - 1)
                {
                    continue;
                }

                var name = WebText.TrimBlanks(declaration[..colon]);
                var value = WebText.TrimBlanks(declaration[(colon + 1)..]);
                if (!name.Equals("width", StringComparison.OrdinalIgnoreCase) && !name.Equals("height", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (IsTinyDimension(value.Replace("!important", string.Empty, StringComparison.Ordinal)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Takes the <c>src</c> (and <c>srcset</c>) off remote images that are trackers: known address or declared pixel.
    /// Returns the new HTML and how many images were neutralised.
    /// </summary>
    public static (string Html, int Count) Neutralize(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var count = 0;
        var result = HtmlAttributes.ReplaceTags("img", html, tag =>
        {
            if (HtmlAttributes.Value("src", tag) is not { } source || !IsRemote(source) || !(IsTracker(source) || DeclaresTinySize(tag)))
            {
                return null;
            }

            count++;
            var edited = HtmlAttributes.Setting("src", BlankImage, tag);
            return HtmlAttributes.Removing("srcset", edited);
        });
        return (result, count);
    }
}
