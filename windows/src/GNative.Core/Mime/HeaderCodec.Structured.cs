using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

internal static partial class HeaderCodec
{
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
}
