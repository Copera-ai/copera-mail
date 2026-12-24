using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>A message date: Unix seconds (UTC) and the zone offset the sender used.</summary>
/// <param name="Unix">Seconds since 1970-01-01T00:00:00Z.</param>
/// <param name="OffsetMinutes">Minutes east of UTC (<c>-180</c> is UTC-3).</param>
public readonly record struct MessageDate(long Unix, int OffsetMinutes);

/// <summary>Header-level codecs: RFC 2047 encoded words, charsets, RFC 2231 parameters and RFC 5322 dates.</summary>
internal static partial class HeaderCodec
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    // MARK: - Charsets

    /// <summary>The .NET encoding for an IANA charset name, or null when unknown.</summary>
    public static Encoding? EncodingForCharset(string name)
    {
        var cleaned = name.Trim('"', ' ').ToLowerInvariant();
        if (cleaned.Length == 0)
        {
            return null;
        }

        if (cleaned == "utf8")
        {
            cleaned = "utf-8";
        }

        try
        {
            // The code-pages provider is used directly, so no process-wide registration is needed.
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(cleaned) ?? Encoding.GetEncoding(cleaned);
            var strict = (Encoding)encoding.Clone();
            strict.DecoderFallback = DecoderFallback.ExceptionFallback;
            return strict;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string DecodeUtf16(byte[] bytes, bool littleEndianDefault)
    {
        var little = littleEndianDefault;
        var start = 0;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            little = true;
            start = 2;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            little = false;
            start = 2;
        }

        var units = new char[(bytes.Length - start) / 2];
        for (var i = 0; i < units.Length; i++)
        {
            var a = bytes[start + (i * 2)];
            var b = bytes[start + (i * 2) + 1];
            units[i] = (char)(little ? a | (b << 8) : (a << 8) | b);
        }

        // Lone surrogates become U+FFFD, like Swift's String(decoding:as: UTF16.self).
        return new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: false)
            .GetString(ToLittleEndianBytes(units));
    }

    private static byte[] ToLittleEndianBytes(char[] units)
    {
        var raw = new byte[units.Length * 2];
        for (var i = 0; i < units.Length; i++)
        {
            raw[i * 2] = (byte)(units[i] & 0xFF);
            raw[(i * 2) + 1] = (byte)(units[i] >> 8);
        }

        return raw;
    }

    /// <summary>windows-1252 for bytes the code page leaves unassigned (those slots turn the whole text into Latin-1).</summary>
    private static string DecodeWindows1252(byte[] bytes)
    {
        foreach (var b in bytes)
        {
            if (b is 0x81 or 0x8D or 0x8F or 0x90 or 0x9D)
            {
                return TextUtil.Latin1(bytes);
            }
        }

        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1252);
        return encoding is null ? TextUtil.Latin1(bytes) : encoding.GetString(bytes);
    }

    /// <summary>Bytes of a text part to text, by the declared charset (with the legacy's fallbacks).</summary>
    public static string DecodeText(byte[] bytes, string? charset)
    {
        var label = charset?.Trim('"', ' ').ToLowerInvariant() ?? "utf-8";
        if (label is "utf-8" or "utf8" or "us-ascii" or "ascii")
        {
            if (TextUtil.ValidUtf8(bytes) is { } text)
            {
                return text;
            }

            // No charset and not UTF-8: in the real world it is almost always windows-1252.
            return charset is null ? DecodeWindows1252(bytes) : TextUtil.LossyUtf8(bytes);
        }

        // Valid UTF-8 with non-ASCII bytes and no NUL is UTF-8, whatever the label says.
        if (Array.IndexOf(bytes, (byte)0) < 0 && Array.Exists(bytes, b => b >= 0x80) && TextUtil.ValidUtf8(bytes) is { } utf8)
        {
            return utf8;
        }

        switch (label)
        {
            case "utf-16" or "utf-16le" or "utf16":
                return DecodeUtf16(bytes, littleEndianDefault: true);
            case "utf-16be":
                return DecodeUtf16(bytes, littleEndianDefault: false);
            case "windows-1252" or "cp1252" or "x-cp1252":
                return DecodeWindows1252(bytes);
        }

        if (EncodingForCharset(label) is { } encoding)
        {
            try
            {
                return encoding.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Invalid for the declared charset: fall through to the lossy fallbacks.
            }
        }

        if (label is "iso-8859-1" or "latin1" or "latin-1" or "l1")
        {
            return TextUtil.Latin1(bytes);
        }

        return TextUtil.LossyUtf8(bytes);
    }

    /// <summary>Header bytes: UTF-8 when valid, else Latin-1/windows-1252.</summary>
    public static string DecodeHeaderBytes(byte[] bytes) => TextUtil.ValidUtf8(bytes) ?? DecodeWindows1252(bytes);

    // MARK: - RFC 2047

    /// <summary>Decodes every <c>=?charset?B|Q?text?=</c> word; whitespace between two adjacent words is dropped.</summary>
    public static string DecodeEncodedWords(string text)
    {
        if (!text.Contains("=?", StringComparison.Ordinal))
        {
            return text;
        }

        var output = new StringBuilder();
        var position = 0;
        var previousWasEncoded = false;
        while (position < text.Length)
        {
            var start = text.IndexOf("=?", position, StringComparison.Ordinal);
            if (start < 0)
            {
                output.Append(text, position, text.Length - position);
                break;
            }

            var before = text.AsSpan(position, start - position);
            if (DecodeWord(text, start) is var (decoded, length))
            {
                var whitespaceOnly = true;
                foreach (var c in before)
                {
                    if (c is not (' ' or '\t' or '\r' or '\n'))
                    {
                        whitespaceOnly = false;
                        break;
                    }
                }

                if (!(previousWasEncoded && whitespaceOnly))
                {
                    output.Append(before);
                }

                output.Append(decoded);
                previousWasEncoded = true;
                position = Math.Min(text.Length, start + length);
            }
            else
            {
                output.Append(before).Append("=?");
                previousWasEncoded = false;
                position = start + 2;
            }
        }

        return output.ToString();
    }

    /// <summary>Parses an encoded word at <paramref name="start"/>; returns the decoded text and the characters consumed.</summary>
    private static (string Text, int Length)? DecodeWord(string text, int start)
    {
        var pieces = text[(start + 2)..].Split('?', 4);
        if (pieces.Length != 4 || !pieces[3].StartsWith('='))
        {
            return null;
        }

        var encoding = pieces[1].ToLowerInvariant();
        var payload = pieces[2];
        if (!(encoding is "b" or "q") || payload.Contains(' ', StringComparison.Ordinal))
        {
            return null;
        }

        var charsetPieces = pieces[0].Split('*', 2, StringSplitOptions.RemoveEmptyEntries);
        var charset = charsetPieces.Length > 0 ? charsetPieces[0] : "utf-8";
        byte[] bytes;
        if (encoding == "b")
        {
            var padded = Padded(payload);
            var buffer = new byte[(padded.Length / 4 * 3) + 3];
            if (!Convert.TryFromBase64String(padded, buffer, out var written))
            {
                return null;
            }

            bytes = buffer[..written];
        }
        else
        {
            bytes = DecodeQ(payload);
        }

        var length = 2 + pieces[0].Length + 1 + 1 + 1 + payload.Length + 2;
        return (DecodeText(bytes, charset), length);
    }

    private static string Padded(string text)
    {
        var remainder = text.Length % 4;
        return remainder == 0 ? text : text + new string('=', 4 - remainder);
    }

    private static byte[] DecodeQ(string text)
    {
        var output = new List<byte>();
        var bytes = Encoding.UTF8.GetBytes(text);
        var index = 0;
        while (index < bytes.Length)
        {
            var b = bytes[index];
            if (b == (byte)'_')
            {
                output.Add(0x20);
            }
            else if (b == (byte)'=' && index + 2 < bytes.Length
                && HexValue(bytes[index + 1]) is { } high && HexValue(bytes[index + 2]) is { } low)
            {
                output.Add((byte)((high << 4) | low));
                index += 2;
            }
            else
            {
                output.Add(b);
            }

            index++;
        }

        return [.. output];
    }

    public static int? HexValue(byte b) => b switch
    {
        >= 0x30 and <= 0x39 => b - 0x30,
        >= 0x61 and <= 0x66 => b - 0x61 + 10,
        >= 0x41 and <= 0x46 => b - 0x41 + 10,
        _ => null,
    };

    /// <summary>Encodes header text. ASCII passes through; anything else becomes UTF-8 encoded words of at most 75 characters.</summary>
    public static string EncodeHeaderText(string text)
    {
        if (TextUtil.IsAscii(text))
        {
            return text;
        }

        var words = new List<string>();
        var chunk = new List<byte>();
        foreach (var rune in text.EnumerateRunes())
        {
            var bytes = Encoding.UTF8.GetBytes(rune.ToString());
            if (chunk.Count + bytes.Length > 42)
            {
                words.Add(EncodedWord(chunk));
                chunk = [];
            }

            chunk.AddRange(bytes);
        }

        if (chunk.Count > 0)
        {
            words.Add(EncodedWord(chunk));
        }

        return string.Join("\r\n ", words);
    }

    private static string EncodedWord(List<byte> bytes) => "=?UTF-8?B?" + Convert.ToBase64String([.. bytes]) + "?=";

    // MARK: - Unfolding and structured values

    /// <summary>Removes the line breaks of a folded header, keeping the whitespace that follows them.</summary>
    public static string Unfold(string value) =>
        value.Replace("\r\n", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal);

    public static string CollapseWhitespace(string value) => TextUtil.CollapseWhitespace(value);
}
