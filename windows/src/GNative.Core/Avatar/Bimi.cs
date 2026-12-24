using System.Text;

namespace GNative.Core.Avatar;

/// <summary>BIMI: reading the TXT record and validating the SVG before it reaches the web view.</summary>
internal static class Bimi
{
    /// <summary>The spec says 32 KB; up to 64 KB is accepted.</summary>
    internal const int MaxSvgBytes = 64 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The <c>l=</c> URL of a <c>v=BIMI1</c> record. https only; an empty <c>l=</c> (the domain declines BIMI) gives null.</summary>
    internal static Uri? ParseRecord(string txt)
    {
        var versionOk = false;
        string? logo = null;
        foreach (var part in txt.Split(';'))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            var key = part[..equals].Trim(' ', '\t').ToLowerInvariant();
            var value = part[(equals + 1)..];
            switch (key)
            {
                case "v":
                    versionOk = string.Equals(value.Trim(' ', '\t'), "bimi1", StringComparison.OrdinalIgnoreCase);
                    break;
                case "l":
                    // The field may someday list several comma-separated URLs.
                    logo = value.Split(',')[0].Trim(' ', '\t');
                    break;
                default:
                    break;
            }
        }

        if (string.IsNullOrEmpty(logo) || !Uri.TryCreate(logo, UriKind.Absolute, out var url))
        {
            return null;
        }

        return versionOk && url.Scheme == Uri.UriSchemeHttps && url.Host.Length > 0 ? url : null;
    }

    /// <summary>The first valid BIMI record among the TXT of <c>default._bimi.&lt;domain&gt;</c>.</summary>
    internal static Uri? FindLogoUrl(IEnumerable<string> txts) => txts.Select(ParseRecord).FirstOrDefault(url => url is not null);

    private static readonly string[] Starts = ["<?xml", "<svg", "<!--", "<!doctype svg"];

    private static readonly string[] Banned =
    [
        "<script", "<foreignobject", "<image", "<iframe", "<object", "<embed", "<audio", "<video", "<animate", "<!entity",
        "javascript:", "<html", "@import", "url(http",
    ];

    /// <summary>
    /// The SVG is a static, harmless document: no script, animation, external object or network reference (SVG Tiny PS, which
    /// BIMI requires, allows none of it). The web view shows it inside an <c>&lt;img&gt;</c>, where scripts do not run, but whatever
    /// should not be there is refused anyway.
    /// </summary>
    internal static bool ValidateSvg(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data.Length > MaxSvgBytes)
        {
            return false;
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        var lower = text.ToLowerInvariant();
        if (lower.StartsWith('\uFEFF'))
        {
            lower = lower[1..];
        }

        lower = lower.TrimStart();
        var startsOk = Starts.Any(prefix => lower.StartsWith(prefix, StringComparison.Ordinal));
        if (!startsOk || !lower.Contains("<svg", StringComparison.Ordinal))
        {
            return false;
        }

        if (Banned.Any(word => lower.Contains(word, StringComparison.Ordinal)) || HasTag(lower, "set") || HasTag(lower, "a"))
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(lower);
        return !HasEventAttribute(bytes) && !HasExternalHref(bytes);
    }

    private static List<int> Positions(string needle, byte[] bytes)
    {
        var pattern = Encoding.UTF8.GetBytes(needle);
        var found = new List<int>();
        var index = 0;
        while (index <= bytes.Length - pattern.Length)
        {
            if (bytes.AsSpan(index, pattern.Length).SequenceEqual(pattern))
            {
                found.Add(index);
                index += pattern.Length;
            }
            else
            {
                index++;
            }
        }

        return found;
    }

    internal static bool IsSpace(byte value) => value == 0x20 || value is >= 0x09 and <= 0x0D;

    /// <summary><c>&lt;name</c> followed by space, <c>/</c> or <c>&gt;</c>.</summary>
    private static bool HasTag(string lower, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(lower);
        var length = name.Length + 1;
        return Positions("<" + name, bytes).Any(start =>
            start + length < bytes.Length && (IsSpace(bytes[start + length]) || bytes[start + length] is 0x2F or 0x3E));
    }

    /// <summary><c>onload=</c>, <c>onclick=</c> and the like.</summary>
    private static bool HasEventAttribute(byte[] bytes) => Positions("on", bytes).Any(start =>
    {
        if (start == 0 || !IsSpace(bytes[start - 1]))
        {
            return false;
        }

        var end = start + 2;
        while (end < bytes.Length && bytes[end] is >= 0x61 and <= 0x7A)
        {
            end++;
        }

        if (end == start + 2)
        {
            return false;
        }

        while (end < bytes.Length && IsSpace(bytes[end]))
        {
            end++;
        }

        return end < bytes.Length && bytes[end] == 0x3D;
    });

    /// <summary><c>href</c>/<c>xlink:href</c> that does not point inside the document itself (<c>#id</c>).</summary>
    private static bool HasExternalHref(byte[] bytes) => Positions("href", bytes).Any(start =>
    {
        var index = start + 4;
        while (index < bytes.Length && IsSpace(bytes[index]))
        {
            index++;
        }

        if (index >= bytes.Length || bytes[index] != 0x3D)
        {
            return false;
        }

        index++;
        while (index < bytes.Length && IsSpace(bytes[index]))
        {
            index++;
        }

        while (index < bytes.Length && bytes[index] is 0x22 or 0x27)
        {
            index++;
        }

        return index >= bytes.Length || bytes[index] != 0x23;
    });
}
