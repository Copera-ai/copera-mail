using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GNative.Core.Mime;

public static partial class MessageBuilder
{
    /// <summary>Every style of line break (<c>\n</c>, <c>\r\n</c>, <c>\r</c>) as CRLF.</summary>
    internal static string Crlf(string text)
    {
        var output = new StringBuilder(text.Length + 16);
        var previousCr = false;
        foreach (var c in text)
        {
            if (c == '\n')
            {
                if (!previousCr)
                {
                    output.Append("\r\n");
                }
            }
            else if (c == '\r')
            {
                output.Append("\r\n");
            }
            else
            {
                output.Append(c);
            }

            previousCr = c == '\r';
        }

        return output.ToString();
    }

    private static byte[] NormalizeLineBreaks(byte[] bytes)
    {
        var output = new List<byte>(bytes.Length + (bytes.Length / 40));
        var index = 0;
        while (index < bytes.Length)
        {
            var b = bytes[index];
            if (b == 0x0D)
            {
                output.Add(0x0D);
                output.Add(0x0A);
                if (index + 1 < bytes.Length && bytes[index + 1] == 0x0A)
                {
                    index++;
                }
            }
            else if (b == 0x0A)
            {
                output.Add(0x0D);
                output.Add(0x0A);
            }
            else
            {
                output.Add(b);
            }

            index++;
        }

        while (output.Count >= 2 && output[^2] == 0x0D && output[^1] == 0x0A)
        {
            output.RemoveRange(output.Count - 2, 2);
        }

        return [.. output];
    }

    private static bool IsSevenBit(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (!Array.TrueForAll(bytes, b => b < 0x80 && b != 0))
        {
            return false;
        }

        return text.Split("\r\n").All(l => l.Length <= 76) && !text.StartsWith("From ", StringComparison.Ordinal);
    }

    private static string Base64Lines(byte[] data)
    {
        var encoded = Convert.ToBase64String(data);
        var lines = new List<string>();
        for (var i = 0; i < encoded.Length; i += 76)
        {
            lines.Add(encoded.Substring(i, Math.Min(76, encoded.Length - i)));
        }

        return string.Join("\r\n", lines);
    }

    /// <summary>Quoted-printable (RFC 2045) with CRLF hard breaks and soft breaks at 76 columns.</summary>
    internal static string QuotedPrintable(byte[] bytes)
    {
        var output = new StringBuilder();
        var lineLength = 0;
        const string Hex = "0123456789ABCDEF";
        var index = 0;
        void Emit(string piece)
        {
            if (lineLength + piece.Length > 75)
            {
                output.Append("=\r\n");
                lineLength = 0;
            }

            output.Append(piece);
            lineLength += piece.Length;
        }

        while (index < bytes.Length)
        {
            var b = bytes[index];
            if (b == 0x0D && index + 1 < bytes.Length && bytes[index + 1] == 0x0A)
            {
                output.Append("\r\n");
                lineLength = 0;
                index += 2;
                continue;
            }

            var nextIsBreak = index + 1 >= bytes.Length || bytes[index + 1] == 0x0D;
            var literal = (b >= 33 && b <= 126 && b != 0x3D) || ((b == 0x20 || b == 0x09) && !nextIsBreak);
            if (literal)
            {
                Emit(((char)b).ToString());
            }
            else
            {
                Emit("=" + Hex[b >> 4] + Hex[b & 0xF]);
            }

            index++;
        }

        return output.ToString();
    }

    private sealed class Writer
    {
        private readonly List<byte> _bytes = [];

        public void Line(string text)
        {
            _bytes.AddRange(Encoding.UTF8.GetBytes(text));
            Crlf();
        }

        public void Header(string name, string value) => Line($"{name}: {value}");

        public void Blank() => Crlf();

        public void Crlf()
        {
            _bytes.Add(0x0D);
            _bytes.Add(0x0A);
        }

        public void Raw(byte[] data) => _bytes.AddRange(data);

        public byte[] ToArray() => [.. _bytes];
    }
}
