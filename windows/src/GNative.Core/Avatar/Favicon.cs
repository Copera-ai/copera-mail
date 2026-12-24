using System.Text;

namespace GNative.Core.Avatar;

/// <summary>Icon candidates of a page: the <c>&lt;link rel="...icon..."&gt;</c> of the home page.</summary>
internal static class Favicon
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>UTF-8 when valid, otherwise each byte as one character (the home page may be in a legacy charset).</summary>
    internal static string Text(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary><c>href</c> of the <c>&lt;link&gt;</c> whose <c>rel</c> contains <c>icon</c>, with <c>apple-touch-icon</c> first (it is the biggest).</summary>
    internal static List<string> IconLinks(string html)
    {
        var bytes = Encoding.UTF8.GetBytes(html);
        var lower = bytes.Select(b => b is >= 0x41 and <= 0x5A ? (byte)(b + 32) : b).ToArray();
        var needle = "<link"u8.ToArray();
        var touch = new List<string>();
        var plain = new List<string>();
        var index = 0;
        while (index + needle.Length < lower.Length)
        {
            if (!lower.AsSpan(index, needle.Length).SequenceEqual(needle))
            {
                index++;
                continue;
            }

            var after = lower[index + needle.Length];
            // "<linkfoo" is not "<link".
            if (!(Bimi.IsSpace(after) || after == 0x2F))
            {
                index++;
                continue;
            }

            var end = Array.IndexOf(lower, (byte)0x3E, index);
            if (end < 0)
            {
                break;
            }

            var attrs = Attributes(bytes.AsSpan(index + needle.Length, end - (index + needle.Length)));
            index = end;
            if (!attrs.TryGetValue("rel", out var relValue) || !attrs.TryGetValue("href", out var hrefValue))
            {
                continue;
            }

            var rel = relValue.ToLowerInvariant();
            var href = hrefValue.Trim();
            if (href.Length == 0 || !rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(token => token.Contains("icon", StringComparison.Ordinal)))
            {
                continue;
            }

            if (rel.Contains("apple-touch-icon", StringComparison.Ordinal))
            {
                touch.Add(href);
            }
            else if (!rel.Contains("mask-icon", StringComparison.Ordinal))
            {
                plain.Add(href);
            }
        }

        touch.AddRange(plain);
        return touch;
    }

    /// <summary>name=value pairs of a tag (single, double or no quotes); names lowercased; the first occurrence of a name wins.</summary>
    internal static Dictionary<string, string> Attributes(ReadOnlySpan<byte> tag)
    {
        var bytes = tag.ToArray();
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        var index = 0;
        while (index < bytes.Length)
        {
            while (index < bytes.Length && (Bimi.IsSpace(bytes[index]) || bytes[index] == 0x2F))
            {
                index++;
            }

            var nameStart = index;
            while (index < bytes.Length && !Bimi.IsSpace(bytes[index]) && bytes[index] != 0x3D && bytes[index] != 0x2F)
            {
                index++;
            }

            var name = Text(bytes.AsSpan(nameStart, index - nameStart)).ToLowerInvariant();
            while (index < bytes.Length && Bimi.IsSpace(bytes[index]))
            {
                index++;
            }

            if (index >= bytes.Length || bytes[index] != 0x3D)
            {
                if (name.Length == 0)
                {
                    index++;
                }

                continue;
            }

            index++;
            while (index < bytes.Length && Bimi.IsSpace(bytes[index]))
            {
                index++;
            }

            string value;
            if (index < bytes.Length && bytes[index] is 0x22 or 0x27)
            {
                var quote = bytes[index];
                index++;
                var valueStart = index;
                while (index < bytes.Length && bytes[index] != quote)
                {
                    index++;
                }

                value = Text(bytes.AsSpan(valueStart, index - valueStart));
                index++;
            }
            else
            {
                var valueStart = index;
                while (index < bytes.Length && !Bimi.IsSpace(bytes[index]))
                {
                    index++;
                }

                value = Text(bytes.AsSpan(valueStart, index - valueStart));
            }

            if (name.Length > 0)
            {
                output.TryAdd(name, value);
            }
        }

        return output;
    }
}
