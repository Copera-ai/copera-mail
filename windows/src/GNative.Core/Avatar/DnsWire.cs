using System.Text;

namespace GNative.Core.Avatar;

/// <summary>DNS wire format (RFC 1035), only what a TXT lookup needs.</summary>
public static class DnsWire
{
    /// <summary>A parsed answer.</summary>
    public sealed record Parsed(bool Truncated, IReadOnlyList<string> Txts);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The <c>nameserver &lt;ip&gt;</c> lines (port 53). Scoped IPv6 (<c>fe80::1%eth0</c>) is ignored.</summary>
    public static IReadOnlyList<DnsServer> ParseResolvConf(string text)
    {
        var servers = new List<DnsServer>();
        foreach (var line in text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= 2 && words[0] == "nameserver" && !words[1].Contains('%', StringComparison.Ordinal)
                && IPAddressCheck.ParseLiteral(words[1]) is not null)
            {
                servers.Add(new DnsServer(words[1]));
            }
        }

        return servers;
    }

    /// <summary>A TXT query (recursion desired) for <paramref name="name"/>; null when a label is empty or over 63 bytes.</summary>
    public static byte[]? BuildQuery(ushort id, string name)
    {
        var output = new List<byte> { (byte)(id >> 8), (byte)(id & 0xFF), 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length is < 1 or > 63)
            {
                return null;
            }

            output.Add((byte)bytes.Length);
            output.AddRange(bytes);
        }

        output.Add(0);
        output.AddRange([0, 16, 0, 1]);
        return [.. output];
    }

    private static int? U16(byte[] buffer, int position) =>
        position >= 0 && position + 1 < buffer.Length ? (buffer[position] << 8) | buffer[position + 1] : null;

    /// <summary>Skips a name (with compression pointers) and returns the next position.</summary>
    private static int? SkipName(byte[] buffer, int start)
    {
        var position = start;
        while (true)
        {
            if (position >= buffer.Length)
            {
                return null;
            }

            var length = buffer[position];
            if (length == 0)
            {
                return position + 1;
            }

            if ((length & 0xC0) == 0xC0)
            {
                return position + 1 < buffer.Length ? position + 2 : null;
            }

            position += 1 + length;
        }
    }

    /// <summary>Reads the answer: checks the id, fails on a server error (SERVFAIL and the like) and joins the TXT. NXDOMAIN is empty.</summary>
    public static Parsed? ParseResponse(byte[] buffer, ushort id)
    {
        if (buffer.Length < 12 || U16(buffer, 0) != id || (buffer[2] & 0x80) == 0)
        {
            return null;
        }

        var truncated = (buffer[2] & 0x02) != 0;
        var rcode = buffer[3] & 0x0F;
        if (rcode is not (0 or 3) || U16(buffer, 4) is not { } questions || U16(buffer, 6) is not { } answers)
        {
            return null;
        }

        var position = 12;
        for (var i = 0; i < questions; i++)
        {
            if (SkipName(buffer, position) is not { } next)
            {
                return null;
            }

            position = next + 4;
        }

        var txts = new List<string>();
        for (var i = 0; i < answers; i++)
        {
            if (SkipName(buffer, position) is not { } next || U16(buffer, next) is not { } type || U16(buffer, next + 8) is not { } rdlen)
            {
                return null;
            }

            position = next + 10;
            if (position + rdlen > buffer.Length)
            {
                return null;
            }

            var rdata = buffer.AsSpan(position, rdlen);
            position += rdlen;
            if (type != 16)
            {
                continue;
            }

            var joined = new List<byte>();
            var index = 0;
            while (index < rdata.Length)
            {
                var length = rdata[index];
                if (index + 1 + length > rdata.Length)
                {
                    return null;
                }

                joined.AddRange(rdata.Slice(index + 1, length));
                index += 1 + length;
            }

            txts.Add(Decode([.. joined]));
        }

        return new Parsed(truncated, txts);
    }

    private static string Decode(byte[] bytes)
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
}
