using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>A message date: Unix seconds (UTC) and the zone offset the sender used.</summary>
/// <param name="Unix">Seconds since 1970-01-01T00:00:00Z.</param>
/// <param name="OffsetMinutes">Minutes east of UTC (<c>-180</c> is UTC-3).</param>
public readonly record struct MessageDate(long Unix, int OffsetMinutes);

/// <summary>Header-level codecs: RFC 2047 encoded words, charsets, RFC 2231 parameters and RFC 5322 dates.</summary>
internal static class HeaderCodec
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

    /// <summary>A header value with its parameters (<c>value; name=token; ...</c>).</summary>
    public sealed class Structured(string value, List<(string Name, string Value)> parameters)
    {
        public string Value { get; } = value;

        public List<(string Name, string Value)> Params { get; } = parameters;

        public string? Param(string name)
        {
            foreach (var (n, v) in Params)
            {
                if (n == name)
                {
                    return v;
                }
            }

            return null;
        }
    }

    private readonly record struct Segment(int Index, bool Encoded, string Text);

    /// <summary>Parses <c>value; name=token; name="quoted"; name*=utf-8''enc; name*0=...</c> (RFC 2045 and RFC 2231).</summary>
    public static Structured ParseStructured(string header)
    {
        var pieces = SplitTopLevel(header, ';');
        var value = pieces[0].Trim().ToLowerInvariant();
        var simple = new List<(string Name, string Value)>();
        var segments = new Dictionary<string, List<Segment>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var piece in pieces.Skip(1))
        {
            var equals = piece.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            var name = piece[..equals].Trim().ToLowerInvariant();
            var text = Unquote(piece[(equals + 1)..].Trim());
            var encoded = false;
            if (name.EndsWith('*'))
            {
                encoded = true;
                name = name[..^1];
            }

            var index = -1;
            var star = name.LastIndexOf('*');
            if (star >= 0 && int.TryParse(name.AsSpan(star + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            {
                index = number;
                name = name[..star];
            }

            if (index < 0 && !encoded)
            {
                simple.Add((name, DecodeEncodedWords(text)));
                continue;
            }

            if (!segments.TryGetValue(name, out var list))
            {
                list = [];
                segments[name] = list;
                order.Add(name);
            }

            list.Add(new Segment(Math.Max(index, 0), encoded, text));
        }

        var parameters = simple;
        foreach (var name in order)
        {
            var sorted = segments[name].OrderBy(s => s.Index).ToList();
            parameters.Add((name, JoinExtended(sorted)));
        }

        return new Structured(value, parameters);
    }

    private static string JoinExtended(List<Segment> sorted)
    {
        var charset = "utf-8";
        var bytes = new List<byte>();
        for (var position = 0; position < sorted.Count; position++)
        {
            var segment = sorted[position];
            var text = segment.Text;
            if (segment.Encoded)
            {
                if (position == 0)
                {
                    var first = text.IndexOf('\'', StringComparison.Ordinal);
                    if (first >= 0)
                    {
                        var second = text.IndexOf('\'', first + 1);
                        if (second >= 0)
                        {
                            charset = text[..first];
                            text = text[(second + 1)..];
                        }
                    }
                }

                bytes.AddRange(PercentDecode(text));
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(text));
            }
        }

        return DecodeText([.. bytes], charset.Length == 0 ? "utf-8" : charset);
    }

    public static byte[] PercentDecode(string text)
    {
        var input = Encoding.UTF8.GetBytes(text);
        var output = new List<byte>(input.Length);
        var index = 0;
        while (index < input.Length)
        {
            if (input[index] == (byte)'%' && index + 2 < input.Length
                && HexValue(input[index + 1]) is { } high && HexValue(input[index + 2]) is { } low)
            {
                output.Add((byte)((high << 4) | low));
                index += 3;
            }
            else
            {
                output.Add(input[index]);
                index++;
            }
        }

        return [.. output];
    }

    public static List<string> SplitTopLevel(string text, char separator)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var escaped = false;
        foreach (var c in text)
        {
            if (escaped)
            {
                current.Append(c);
                escaped = false;
                continue;
            }

            if (quoted && c == '\\')
            {
                current.Append(c);
                escaped = true;
                continue;
            }

            if (c == '"')
            {
                quoted = !quoted;
            }

            if (c == separator && !quoted)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        result.Add(current.ToString());
        return result;
    }

    public static string Unquote(string text)
    {
        if (!text.StartsWith('"'))
        {
            return text;
        }

        var output = new StringBuilder();
        var escaped = false;
        foreach (var c in text.AsSpan(1))
        {
            if (escaped)
            {
                output.Append(c);
                escaped = false;
                continue;
            }

            if (c == '\\')
            {
                escaped = true;
                continue;
            }

            if (c == '"')
            {
                break;
            }

            output.Append(c);
        }

        return output.ToString();
    }

    // MARK: - Dates

    /// <summary>RFC 5322 date (with the obsolete zone names) to Unix seconds and the zone offset in minutes.</summary>
    public static MessageDate? ParseDate(string text)
    {
        var cleaned = text;
        var open = cleaned.IndexOf('(', StringComparison.Ordinal);
        if (open >= 0)
        {
            cleaned = cleaned[..open];
        }

        var items = TextUtil.SplitWhere(cleaned.Replace(',', ' '), c => c is ' ' or '\t');
        if (items.Count > 0 && !items[0].Any(char.IsDigit))
        {
            items.RemoveAt(0);
        }

        if (items.Count < 4 || !TryInt(items[0], out var day))
        {
            return null;
        }

        var monthIndex = Array.IndexOf(Months, TextUtil.Prefix(items[1], 3).ToLowerInvariant());
        if (monthIndex < 0 || !TryInt(items[2], out var year))
        {
            return null;
        }

        if (year < 50)
        {
            year += 2000;
        }
        else if (year < 100)
        {
            year += 1900;
        }

        var time = new List<int>();
        foreach (var piece in items[3].Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryInt(piece, out var n))
            {
                time.Add(n);
            }
        }

        if (time.Count < 2 || day is < 1 or > 31)
        {
            return null;
        }

        var seconds = time.Count > 2 ? time[2] : 0;
        var offset = items.Count > 4 ? ZoneOffset(items[4]) : 0;
        long days = DaysFromCivil(year, monthIndex + 1, day);
        var local = (days * 86_400) + (time[0] * 3_600L) + (time[1] * 60L) + seconds;
        return new MessageDate(local - (offset * 60L), offset);
    }

    private static bool TryInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    private static int ZoneOffset(string zone)
    {
        switch (zone.ToLowerInvariant())
        {
            case "ut" or "utc" or "gmt" or "z": return 0;
            case "est": return -300;
            case "edt": return -240;
            case "cst": return -360;
            case "cdt": return -300;
            case "mst": return -420;
            case "mdt": return -360;
            case "pst": return -480;
            case "pdt": return -420;
        }

        if (zone.Length < 5 || zone[0] is not ('+' or '-'))
        {
            return 0;
        }

        var digits = zone.Substring(1, Math.Min(4, zone.Length - 1));
        if (!int.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return 0;
        }

        var minutes = ((value / 100) * 60) + (value % 100);
        return zone[0] == '-' ? -minutes : minutes;
    }

    /// <summary>Days since 1970-01-01 of a proleptic Gregorian date.</summary>
    public static int DaysFromCivil(int year, int month, int day)
    {
        var adjusted = month <= 2 ? year - 1 : year;
        var era = (adjusted >= 0 ? adjusted : adjusted - 399) / 400;
        var yearOfEra = adjusted - (era * 400);
        var shifted = month > 2 ? month - 3 : month + 9;
        var dayOfYear = (((153 * shifted) + 2) / 5) + day - 1;
        var dayOfEra = (yearOfEra * 365) + (yearOfEra / 4) - (yearOfEra / 100) + dayOfYear;
        return (era * 146_097) + dayOfEra - 719_468;
    }

    /// <summary>Inverse of <see cref="DaysFromCivil"/> (64-bit, so hostile timestamps cannot overflow).</summary>
    public static (long Year, int Month, int Day) CivilFromDays(long days)
    {
        var shifted = days + 719_468;
        var era = (shifted >= 0 ? shifted : shifted - 146_096) / 146_097;
        var dayOfEra = shifted - (era * 146_097);
        var yearOfEra = (dayOfEra - (dayOfEra / 1_460) + (dayOfEra / 36_524) - (dayOfEra / 146_096)) / 365;
        var dayOfYear = dayOfEra - ((365 * yearOfEra) + (yearOfEra / 4) - (yearOfEra / 100));
        var monthIndex = ((5 * dayOfYear) + 2) / 153;
        var day = (int)(dayOfYear - (((153 * monthIndex) + 2) / 5) + 1);
        var month = (int)(monthIndex < 10 ? monthIndex + 3 : monthIndex - 9);
        var year = yearOfEra + (era * 400) + (month <= 2 ? 1 : 0);
        return (year, month, day);
    }
}
