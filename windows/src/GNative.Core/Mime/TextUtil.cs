using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>Small text helpers that give .NET strings the behavior the Swift code relies on.</summary>
internal static class TextUtil
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// UTF-8 bytes to text, replacing invalid sequences with U+FFFD. Hostile or truncated input is the normal case in a mail reader,
    /// so a lossy conversion is the intended behavior and a failable one would only push the same fallback to every caller.
    /// </summary>
    public static string LossyUtf8(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);

    /// <summary>The text when the bytes are valid UTF-8, else null.</summary>
    public static string? ValidUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Latin-1: every byte is the code point of the same value.</summary>
    public static string Latin1(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>Space, tab and the Unicode space separators (Foundation's <c>.whitespaces</c>).</summary>
    public static bool IsHorizontalSpace(char c) =>
        c == '\t' || char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// <summary>Foundation's <c>.whitespacesAndNewlines</c>.</summary>
    public static bool IsWhitespace(char c) => char.IsWhiteSpace(c);

    public static string TrimWhitespaceAndNewlines(string text) => text.Trim();

    public static string TrimHorizontal(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsHorizontalSpace(text[start]))
        {
            start++;
        }

        while (end > start && IsHorizontalSpace(text[end - 1]))
        {
            end--;
        }

        return text[start..end];
    }

    /// <summary>At most <paramref name="count"/> characters, never cutting a surrogate pair.</summary>
    public static string Prefix(string text, int count)
    {
        if (count <= 0)
        {
            return string.Empty;
        }

        if (text.Length <= count)
        {
            return text;
        }

        var cut = count;
        if (char.IsLowSurrogate(text[cut]) && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut];
    }

    /// <summary>At most the last <paramref name="count"/> characters, never cutting a surrogate pair.</summary>
    public static string Suffix(string text, int count)
    {
        if (text.Length <= count)
        {
            return text;
        }

        var cut = text.Length - count;
        if (char.IsLowSurrogate(text[cut]) && char.IsHighSurrogate(text[cut - 1]))
        {
            cut++;
        }

        return text[cut..];
    }

    public static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    public static bool IsAscii(string text)
    {
        foreach (var c in text)
        {
            if (c > 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Splits on <paramref name="separator"/> without empty pieces (Swift's default <c>split</c>).</summary>
    public static List<string> SplitNonEmpty(string text, char separator)
    {
        var result = new List<string>();
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] == separator)
            {
                if (i > start)
                {
                    result.Add(text[start..i]);
                }

                start = i + 1;
            }
        }

        return result;
    }

    /// <summary>Splits on whitespace without empty pieces.</summary>
    public static List<string> SplitWhitespace(string text) => SplitWhere(text, IsWhitespace);

    public static List<string> SplitWhere(string text, Func<char, bool> isSeparator)
    {
        var result = new List<string>();
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (isSeparator(text[i]))
            {
                if (start >= 0)
                {
                    result.Add(text[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        if (start >= 0)
        {
            result.Add(text[start..]);
        }

        return result;
    }

    /// <summary>Whitespace runs collapsed to single spaces, ends trimmed.</summary>
    public static string CollapseWhitespace(string value) => string.Join(' ', SplitWhitespace(value));
}
