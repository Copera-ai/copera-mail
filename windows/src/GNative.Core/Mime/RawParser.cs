using System.Text;

namespace GNative.Core.Mime;

/// <summary>A parsed header block of a (sub)message: fields in order, values unfolded and still RFC 2047-encoded.</summary>
internal sealed class HeaderFields
{
    public List<(string Name, string Value)> Fields { get; } = [];

    public string? First(string name)
    {
        foreach (var (n, v) in Fields)
        {
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
            {
                return v;
            }
        }

        return null;
    }

    public List<string> All(string name) =>
        Fields.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)).Select(f => f.Value).ToList();
}

/// <summary>Reads RFC 5322 bytes into the internal part tree. Tolerant: broken MIME is read as well as possible.</summary>
internal static class RawParser
{
    private static readonly HashSet<string> KnownHeaders = new(StringComparer.Ordinal)
    {
        "from", "to", "cc", "bcc", "subject", "date", "message-id", "content-type", "mime-version", "reply-to", "sender",
        "in-reply-to", "references", "received", "return-path", "content-transfer-encoding", "content-disposition",
        "content-id", "content-description", "delivered-to", "list-id", "list-unsubscribe", "x-mailer", "user-agent",
    };

    public static (HeaderFields Headers, Part Root) Parse(byte[] raw)
    {
        var (fields, bodyStart) = ReadHeaders(raw, 0, raw.Length);
        if (!fields.Fields.Any(f => KnownHeaders.Contains(f.Name.ToLowerInvariant())))
        {
            throw new MimeException(MimeErrorKind.NotAMessage);
        }

        var root = ParsePart(raw, fields, (bodyStart, raw.Length), string.Empty, 0);
        return (fields, root);
    }

    // MARK: - Headers

    /// <summary>Reads header lines from <paramref name="start"/> until the blank line (or a line that is not a header).</summary>
    public static (HeaderFields Fields, int BodyStart) ReadHeaders(byte[] bytes, int start, int end)
    {
        var result = new HeaderFields();
        var position = start;
        string? currentName = null;
        var currentValue = new List<byte>();

        void Flush()
        {
            if (currentName is not null)
            {
                result.Fields.Add((currentName, TextUtil.TrimHorizontal(HeaderCodec.DecodeHeaderBytes([.. currentValue]))));
            }

            currentName = null;
            currentValue = [];
        }

        while (position < end)
        {
            var lineEnd = position;
            while (lineEnd < end && bytes[lineEnd] != 0x0A)
            {
                lineEnd++;
            }

            var next = Math.Min(lineEnd + 1, end);
            var content = lineEnd;
            if (content > position && bytes[content - 1] == 0x0D)
            {
                content--;
            }

            if (content == position)
            {
                Flush();
                return (result, next);
            }

            if (bytes[position] == 0x20 || bytes[position] == 0x09)
            {
                if (currentName is not null)
                {
                    for (var i = position; i < content; i++)
                    {
                        currentValue.Add(bytes[i]);
                    }
                }
            }
            else if (FindColon(bytes, position, content) is var colon && colon > position)
            {
                Flush();
                currentName = TextUtil.LossyUtf8(bytes.AsSpan(position, colon - position));
                for (var i = colon + 1; i < content; i++)
                {
                    currentValue.Add(bytes[i]);
                }
            }
            else
            {
                Flush();
                return (result, position);
            }

            position = next;
        }

        Flush();
        return (result, end);
    }

    /// <summary>Index of the first colon of the line when no space or tab comes before it; otherwise -1.</summary>
    private static int FindColon(byte[] bytes, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            if (bytes[i] == 0x3A)
            {
                return i;
            }

            if (bytes[i] == 0x20 || bytes[i] == 0x09)
            {
                return -1;
            }
        }

        return -1;
    }

    // MARK: - Parts

    public static Part ParsePart(byte[] bytes, HeaderFields headers, (int Start, int End) body, string id, int depth)
    {
        var (bodyStart, end) = body;
        var part = new Part { Id = id };
        var typeHeader = headers.First("Content-Type") is { } typeText ? HeaderCodec.ParseStructured(typeText) : null;
        var (contentType, parameters) = NormalizedType(typeHeader);
        part.ContentType = contentType;
        part.Params = parameters;
        var dispositionHeader = headers.First("Content-Disposition") is { } dispositionText ? HeaderCodec.ParseStructured(dispositionText) : null;
        part.Disposition = dispositionHeader?.Value switch
        {
            "attachment" => Disposition.Attachment,
            "inline" => Disposition.Inline,
            _ => Disposition.Unspecified,
        };
        var name = dispositionHeader?.Param("filename") ?? typeHeader?.Param("name");
        var trimmedName = name?.Trim();
        part.Filename = string.IsNullOrEmpty(trimmedName) ? null : trimmedName;
        var cid = headers.First("Content-ID") is { } cidText ? CleanId(cidText) : null;
        part.ContentId = string.IsNullOrEmpty(cid) ? null : cid;
        part.TransferEncoding = TextUtil.TrimHorizontal(headers.First("Content-Transfer-Encoding") ?? "7bit").ToLowerInvariant();
        part.RawBody = (bodyStart, end);

        if (part.IsMultipart && depth < Part.MaxDepth && part.Param("boundary") is { Length: > 0 } boundary)
        {
            var ranges = SplitMultipart(bytes, bodyStart, end, boundary);
            for (var index = 0; index < ranges.Count; index++)
            {
                var range = ranges[index];
                var (fields, childBodyStart) = ReadHeaders(bytes, range.Start, range.End);
                part.Children.Add(ParsePart(
                    bytes, fields, (childBodyStart, Math.Max(childBodyStart, range.End)), Part.ChildId(id, index), depth + 1));
            }

            return part;
        }

        var decoded = TransferDecode(bytes.AsSpan(bodyStart, end - bodyStart).ToArray(), part.TransferEncoding);
        part.Size = decoded.Length;
        if (part.MainType == "text")
        {
            part.Data = PartData.FromText(HeaderCodec.DecodeText(decoded, part.Param("charset")));
        }
        else if (part.ContentId is not null)
        {
            part.Data = PartData.FromBytes(decoded);
        }

        return part;
    }

    private static (string Type, List<(string Name, string Value)> Params) NormalizedType(HeaderCodec.Structured? header)
    {
        if (header is null || header.Value.Length == 0)
        {
            return ("text/plain", []);
        }

        var pieces = header.Value.Split('/', 2).Select(p => TextUtil.TrimHorizontal(p)).ToArray();
        var main = pieces[0];
        string sub;
        if (pieces.Length > 1 && pieces[1].Length > 0)
        {
            sub = pieces[1];
        }
        else
        {
            sub = main == "text" ? "plain" : (main == "multipart" ? "mixed" : "octet-stream");
        }

        return ($"{main}/{sub}", header.Params);
    }

    public static string CleanId(string id) =>
        TextUtil.TrimHorizontal(TextUtil.TrimHorizontal(id).Trim('<', '>'));

    // MARK: - Multipart

    /// <summary>Ranges of the parts between delimiter lines; an unterminated last part runs to the end.</summary>
    public static List<(int Start, int End)> SplitMultipart(byte[] bytes, int start, int end, string boundary)
    {
        var delimiter = Encoding.UTF8.GetBytes("--" + boundary);
        var ranges = new List<(int Start, int End)>();
        int? partStart = null;
        var position = start;
        while (position < end)
        {
            var lineEnd = position;
            while (lineEnd < end && bytes[lineEnd] != 0x0A)
            {
                lineEnd++;
            }

            var next = Math.Min(lineEnd + 1, end);
            if (IsDelimiter(bytes, position, lineEnd, delimiter))
            {
                if (partStart is { } from)
                {
                    var upper = position;
                    // The line break before a delimiter belongs to the delimiter.
                    if (upper > from && bytes[upper - 1] == 0x0A)
                    {
                        upper--;
                    }

                    if (upper > from && bytes[upper - 1] == 0x0D)
                    {
                        upper--;
                    }

                    ranges.Add((from, Math.Max(upper, from)));
                }

                var closing = lineEnd - position >= delimiter.Length + 2
                    && bytes[position + delimiter.Length] == 0x2D && bytes[position + delimiter.Length + 1] == 0x2D;
                if (closing)
                {
                    return ranges;
                }

                partStart = next;
            }

            position = next;
        }

        if (partStart is { } last && last <= end)
        {
            ranges.Add((last, end));
        }

        return ranges;
    }

    private static bool IsDelimiter(byte[] bytes, int position, int lineEnd, byte[] delimiter)
    {
        if (lineEnd - position < delimiter.Length || !bytes.AsSpan(position, delimiter.Length).SequenceEqual(delimiter))
        {
            return false;
        }

        var index = position + delimiter.Length;
        if (index + 1 < lineEnd && bytes[index] == 0x2D && bytes[index + 1] == 0x2D)
        {
            index += 2;
        }

        while (index < lineEnd)
        {
            var b = bytes[index];
            if (b != 0x20 && b != 0x09 && b != 0x0D)
            {
                return false;
            }

            index++;
        }

        return true;
    }

    // MARK: - Transfer encodings

    public static byte[] TransferDecode(byte[] body, string encoding) => encoding switch
    {
        "base64" => Base64Decode(body),
        "quoted-printable" => QuotedPrintableDecode(body),
        _ => body,
    };

    /// <summary>Lenient base64 (standard and URL alphabets): anything else, padding included, is skipped.</summary>
    public static byte[] Base64Decode(ReadOnlySpan<byte> input)
    {
        var output = new List<byte>(input.Length * 3 / 4);
        uint accumulator = 0;
        var bits = 0;
        foreach (var b in input)
        {
            uint value;
            switch (b)
            {
                case >= 0x41 and <= 0x5A: value = (uint)(b - 0x41); break;
                case >= 0x61 and <= 0x7A: value = (uint)(b - 0x61 + 26); break;
                case >= 0x30 and <= 0x39: value = (uint)(b - 0x30 + 52); break;
                case 0x2B or 0x2D: value = 62; break;
                case 0x2F or 0x5F: value = 63; break;
                default: continue;
            }

            accumulator = (accumulator << 6) | value;
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)((accumulator >> bits) & 0xFF));
            }
        }

        return [.. output];
    }

    public static byte[] QuotedPrintableDecode(byte[] input)
    {
        var output = new List<byte>(input.Length);
        var index = 0;
        while (index < input.Length)
        {
            var b = input[index];
            if (b == 0x3D)
            {
                if (index + 2 < input.Length && HeaderCodec.HexValue(input[index + 1]) is { } high && HeaderCodec.HexValue(input[index + 2]) is { } low)
                {
                    output.Add((byte)((high << 4) | low));
                    index += 3;
                    continue;
                }

                // Soft line break: "=" then optional spaces, then CRLF or LF.
                var cursor = index + 1;
                while (cursor < input.Length && (input[cursor] == 0x20 || input[cursor] == 0x09))
                {
                    cursor++;
                }

                if (cursor < input.Length && input[cursor] == 0x0D)
                {
                    cursor++;
                }

                if (cursor < input.Length && input[cursor] == 0x0A)
                {
                    index = cursor + 1;
                    continue;
                }

                if (cursor >= input.Length)
                {
                    // A dangling "=" at the end of the data.
                    index = input.Length;
                    continue;
                }
            }

            output.Add(b);
            index++;
        }

        return [.. output];
    }

    // MARK: - Extraction

    /// <summary>The bytes of a part as the sender sent them: transfer encoding undone, charset intact.</summary>
    public static byte[] Extract(byte[] raw, string partId)
    {
        var (_, root) = Parse(raw);
        var current = root;
        if (partId.Length > 0)
        {
            foreach (var step in partId.Split('.'))
            {
                if (step.Length == 0 || !step.All(TextUtil.IsAsciiDigit) || !int.TryParse(step, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var position)
                    || !current.IsMultipart || position >= current.Children.Count)
                {
                    throw new MimeException(MimeErrorKind.PartNotFound, partId);
                }

                current = current.Children[position];
            }
        }

        if (current.IsMultipart || current.RawBody is not { } range)
        {
            throw new MimeException(MimeErrorKind.PartNotFound, partId);
        }

        return TransferDecode(raw.AsSpan(range.Start, range.End - range.Start).ToArray(), current.TransferEncoding);
    }
}
