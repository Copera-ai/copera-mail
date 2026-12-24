using System.Text;

namespace GNative.Core.Avatar;

/// <summary>Addresses and domains: normalization, organizational domain and the list of generic (personal mail) domains.</summary>
public static class AvatarDomain
{
    /// <summary>Splits <c>local@domain</c>, lowercased. Only ASCII domains with a dot that do not look like an IP.</summary>
    internal static (string Local, string Domain)? SplitAddress(string address)
    {
        var lowered = address.Trim().ToLowerInvariant();
        var at = lowered.LastIndexOf('@');
        if (at < 0)
        {
            return null;
        }

        var local = lowered[..at];
        var domain = lowered[(at + 1)..];
        return local.Length > 0 && ValidHost(domain) ? (local, domain) : null;
    }

    /// <summary>A plausible host name: ASCII labels (letters, digits, <c>-</c>), at least one dot, not numeric at the end.</summary>
    internal static bool ValidHost(string host)
    {
        if (Encoding.UTF8.GetByteCount(host) > 253 || !host.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        var labels = host.Split('.');
        var labelsOk = labels.All(label =>
            label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-'
            && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
        // 1.2.3.4 or localhost.1: no IPs and no numeric TLD.
        var numericTld = labels[^1].All(char.IsAsciiDigit);
        return labelsOk && !numericTld;
    }

    // There is no public suffix list in the BCL, so a compact one stands in: country-code TLDs with their usual second levels
    // (co.uk, com.br) and the best-known private suffixes. A domain under an unknown multi-label suffix resolves to a broader
    // organizational domain, which only makes the favicon lookup fall on that suffix (and fail), never on a stranger's domain.
    private static readonly HashSet<string> SecondLevels = new(StringComparer.Ordinal)
    {
        "co", "com", "org", "net", "gov", "edu", "ac", "or", "ne", "go", "gob", "mil", "nom", "ltd", "plc", "sch", "id", "web",
    };

    private static readonly HashSet<string> PrivateSuffixes = new(StringComparer.Ordinal)
    {
        "github.io", "gitlab.io", "blogspot.com", "herokuapp.com", "vercel.app", "netlify.app", "pages.dev", "workers.dev",
        "cloudfront.net", "azurewebsites.net", "appspot.com", "web.app", "firebaseapp.com", "myshopify.com", "wordpress.com",
    };

    private static bool IsPublicSuffix(ReadOnlySpan<string> labels)
    {
        if (PrivateSuffixes.Contains(string.Join('.', labels.ToArray())))
        {
            return true;
        }

        return labels.Length == 2 && labels[1].Length == 2 && SecondLevels.Contains(labels[0]);
    }

    /// <summary>The organizational domain (<c>mail.github.com</c> gives <c>github.com</c>, <c>a.b.co.uk</c> gives <c>b.co.uk</c>).</summary>
    internal static string? OrgDomain(string host)
    {
        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(label => label.Length == 0))
        {
            return null;
        }

        var suffixLength = 1;
        foreach (var length in new[] { 3, 2 })
        {
            if (labels.Length >= length && IsPublicSuffix(labels.AsSpan(labels.Length - length)))
            {
                suffixLength = length;
                break;
            }
        }

        return labels.Length > suffixLength ? string.Join('.', labels.AsSpan(labels.Length - suffixLength - 1).ToArray()) : null;
    }

    /// <summary><paramref name="host"/> is the organizational domain <paramref name="org"/> or a subdomain of it.</summary>
    internal static bool Within(string host, string org)
    {
        var lowered = host.ToLowerInvariant().TrimEnd('.');
        return lowered == org || lowered.EndsWith("." + org, StringComparison.Ordinal);
    }

    private static readonly HashSet<string> GenericDomains = new(StringComparer.Ordinal)
    {
        "gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "live.com", "msn.com", "yahoo.com", "ymail.com", "rocketmail.com",
        "icloud.com", "me.com", "mac.com", "aol.com", "proton.me", "protonmail.com", "pm.me", "gmx.com", "gmx.net", "gmx.de",
        "mail.com", "zoho.com", "yandex.com", "yandex.ru", "mail.ru", "qq.com", "163.com", "126.com", "fastmail.com", "fastmail.fm",
        "hey.com", "web.de", "t-online.de", "orange.fr", "free.fr", "laposte.net", "libero.it", "uol.com.br", "bol.com.br",
        "terra.com.br", "ig.com.br", "naver.com", "daum.net",
    };

    // First labels of providers that exist in many countries (yahoo.co.uk, hotmail.fr, outlook.com.br).
    private static readonly HashSet<string> GenericLabels = new(StringComparer.Ordinal)
    {
        "yahoo", "hotmail", "outlook", "live", "gmail", "icloud",
    };

    /// <summary>The organizational domain belongs to a personal mail provider.</summary>
    internal static bool IsGeneric(string org)
    {
        var first = org.Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return GenericDomains.Contains(org) || (first is not null && GenericLabels.Contains(first));
    }

    /// <summary>The domain belongs to a personal mail provider (Gmail, Outlook, iCloud...): no domain logo or icon.</summary>
    public static bool IsGenericDomain(string domain)
    {
        var org = OrgDomain(domain.ToLowerInvariant());
        return org is not null && IsGeneric(org);
    }
}

/// <summary>Automated senders ("no-reply" and similar): the UI shows the neutral icon instead of initials.</summary>
public static class AutomatedSender
{
    private static readonly string[] Anywhere = ["noreply", "donotreply", "dontreply", "mailerdaemon", "autoreply"];
    private static readonly string[] Prefixes = ["postmaster", "bounce", "notification", "automated", "daemon", "mailer", "unsubscribe"];

    /// <summary>
    /// True when the local part of <paramref name="address"/> is one of the machine mailboxes. Separators and a <c>+tag</c> do not
    /// matter: <c>No-Reply</c>, <c>no_reply</c>, <c>do.not.reply+abc</c> and <c>bounces+123</c> all count.
    /// </summary>
    public static bool IsAutomated(string address)
    {
        if (AvatarDomain.SplitAddress(address) is not (var local, _))
        {
            return false;
        }

        var compact = new string(local.Where(c => c is not ('-' or '_' or '.')).ToArray());
        return Anywhere.Any(word => compact.Contains(word, StringComparison.Ordinal))
            || Prefixes.Any(prefix => compact.StartsWith(prefix, StringComparison.Ordinal));
    }
}
