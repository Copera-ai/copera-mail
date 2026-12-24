using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

public static partial class LoginCodeDetector
{
    private static List<Uri> TextUrls(string text)
    {
        var output = new List<Uri>();
        var position = 0;
        while (true)
        {
            var found = text.IndexOf("http", position, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }

            var tail = text[found..];
            if (tail.StartsWith("http://", StringComparison.Ordinal) || tail.StartsWith("https://", StringComparison.Ordinal))
            {
                var end = tail.Length;
                for (var i = 0; i < tail.Length; i++)
                {
                    if (char.IsWhiteSpace(tail[i]) || "<>\"')]".Contains(tail[i], StringComparison.Ordinal))
                    {
                        end = i;
                        break;
                    }
                }

                var candidate = tail[..end].TrimEnd('.', ',', ';', '!');
                if (Uri.TryCreate(candidate, UriKind.Absolute, out var url) && url.Host.Length > 0)
                {
                    output.Add(url);
                }

                position = found + Math.Max(end, 4);
            }
            else
            {
                position = found + 4;
            }
        }

        return output;
    }

    private static bool LongToken(string segment)
    {
        var scalars = ScalarsOf(segment);
        if (!scalars.All(s => IsAsciiAlnum(s) || s is '-' or '_' or '.' or '~' or '%' or '='))
        {
            return false;
        }

        var length = scalars.Length;
        var hasDigit = scalars.Any(IsAsciiDigit);
        var hasLetter = scalars.Any(IsAsciiAlpha);
        return length >= 32 || (length >= 20 && hasDigit && hasLetter);
    }

    private static bool HasLongToken(Uri uri)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(LongToken))
        {
            return true;
        }

        var query = uri.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            string value;
            try
            {
                value = Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
            catch (UriFormatException)
            {
                continue;
            }

            if (LongToken(value))
            {
                return true;
            }

            var scalars = ScalarsOf(value);
            if (scalars.Length >= 16 && scalars.Any(IsAsciiDigit) && scalars.All(s => IsAsciiAlnum(s) || s is '-' or '_' or '.'))
            {
                return true;
            }
        }

        return false;
    }

    private static LoginConfidence? LinkConfidence(Uri url, Haystack haystack)
    {
        if (!url.IsAbsoluteUri || !(url.Scheme is "http" or "https"))
        {
            return null;
        }

        var lower = (url.AbsolutePath + url.Query).ToLowerInvariant();
        var whole = url.Host.ToLowerInvariant() + lower;
        if (LinkExcluded.Any(e => whole.Contains(e, StringComparison.Ordinal)))
        {
            return null;
        }

        var strong = StrongLinkHints.Any(h => lower.Contains(h, StringComparison.Ordinal));
        var hinted = strong || LinkHints.Any(h => lower.Contains(h, StringComparison.Ordinal));
        if (!hinted || !HasLongToken(url) || !haystack.HasAnyKeyword)
        {
            return null;
        }

        return strong && haystack.HasSubjectKeyword ? LoginConfidence.High : LoginConfidence.Medium;
    }

    // MARK: - Sender

    /// <summary>"Name &lt;a@b.c&gt;" or "a@b.c" to ("a", "b.c") in lower case.</summary>
    private static (string Local, string Domain)? AddressParts(string sender)
    {
        var address = sender;
        var open = sender.LastIndexOf('<');
        var close = sender.LastIndexOf('>');
        if (open >= 0 && close >= 0 && open < close)
        {
            address = sender[(open + 1)..close];
        }

        var pieces = TextUtil.TrimHorizontal(address.ToLowerInvariant()).Split('@');
        return pieces.Length == 2 ? (pieces[0], pieces[1]) : null;
    }

    /// <summary>CI and repository notification senders (GitHub Actions, GitLab pipelines, ...): their mail carries commit ids, not codes.</summary>
    internal static bool IsNotificationBot(string sender)
    {
        if (AddressParts(sender) is not { } parts)
        {
            return false;
        }

        if (!BotDomains.Any(d => parts.Domain.Contains(d, StringComparison.Ordinal)))
        {
            return false;
        }

        return parts.Domain != "github.com" || BotLocalParts.Contains(parts.Local);
    }
}
