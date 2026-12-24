using System.Globalization;
using System.Text;

namespace GNative.Core.Web;

/// <summary>
/// Small text helpers shared by the web layer. They reproduce the exact character sets the Swift code relies on
/// (<c>CharacterSet.whitespaces</c> and <c>.whitespacesAndNewlines</c>), which differ from <see cref="string.Trim()"/>.
/// </summary>
internal static class WebText
{
    /// <summary>Match timeout of every regular expression of the web layer (hostile HTML must not hang the reader).</summary>
    public const int RegexTimeoutMs = 5000;

    /// <summary>Space separators and tab, as Foundation's <c>.whitespaces</c>.</summary>
    public static bool IsBlank(char c) => c == '\t' || char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// <summary>Blanks plus line terminators, as Foundation's <c>.whitespacesAndNewlines</c>.</summary>
    public static bool IsBlankOrNewline(char c) =>
        IsBlank(c) || (c >= '\u000A' && c <= '\u000D') || c == '\u0085' || c == '\u2028' || c == '\u2029';

    public static string TrimBlanks(string text) => Trim(text, IsBlank);

    public static string TrimBlanksAndNewlines(string text) => Trim(text, IsBlankOrNewline);

    public static string Trim(string text, Func<char, bool> isTrimmed)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && isTrimmed(text[start]))
        {
            start++;
        }

        while (end > start && isTrimmed(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    public static string TrimChars(string text, string characters)
    {
        return Trim(text, c => characters.Contains(c, StringComparison.Ordinal));
    }

    /// <summary>Escapes the four characters that matter in HTML text and attribute values.</summary>
    public static string Escape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>Strict double parsing (no spaces, no thousands separators), like Swift's <c>Double(String)</c>.</summary>
    public static bool TryParseDouble(string text, out double value)
    {
        value = 0;
        if (text.Length == 0 || text.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static double? ParseDouble(string text) => TryParseDouble(text, out var value) ? value : null;

    public static string Fixed2(double value) => value.ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>
    /// Decodes <c>%XX</c> escapes as UTF-8, like <c>String.removingPercentEncoding</c>: <c>null</c> when an escape is
    /// incomplete or the bytes are not valid UTF-8.
    /// </summary>
    public static string? PercentDecode(string text)
    {
        if (!text.Contains('%', StringComparison.Ordinal))
        {
            return text;
        }

        var bytes = new List<byte>(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c != '%')
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(char.IsHighSurrogate(c) && index + 1 < text.Length
                    ? text.Substring(index++, 2)
                    : c.ToString()));
                continue;
            }

            if (index + 2 >= text.Length)
            {
                return null;
            }

            if (!byte.TryParse(text.AsSpan(index + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b))
            {
                return null;
            }

            bytes.Add(b);
            index += 2;
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Percent-encodes everything but ASCII letters, digits and <c>-._~</c> (UTF-8 for the rest).</summary>
    public static string PercentEncodeSegment(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            if (b < 0x80 && (char.IsAsciiLetterOrDigit((char)b) || b == '-' || b == '.' || b == '_' || b == '~'))
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }
}
