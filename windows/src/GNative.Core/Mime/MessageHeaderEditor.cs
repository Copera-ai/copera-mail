using System.Text;

namespace GNative.Core.Mime;

/// <summary>The app's own headers on queued messages (<c>X-Copera-Mail-Send-Id</c>, <c>X-Copera-Mail-Send-At</c>), and edits of a header block.</summary>
public static class MessageHeaderEditor
{
    public const string SendIdHeader = "X-Copera-Mail-Send-Id";

    public const string SendAtHeader = "X-Copera-Mail-Send-At";

    private static int HeaderEnd(byte[] mime)
    {
        for (var index = 0; index < mime.Length; index++)
        {
            if (mime[index] == 0x0A && index + 1 < mime.Length && mime[index + 1] == 0x0A)
            {
                return index + 1;
            }

            if (mime[index] == 0x0A && index + 2 < mime.Length && mime[index + 1] == 0x0D && mime[index + 2] == 0x0A)
            {
                return index + 1;
            }
        }

        return mime.Length;
    }

    /// <summary>Splits the header block into lines (with terminators) grouped by field (continuations included).</summary>
    private static List<(int Start, int End)> Fields(byte[] mime)
    {
        var end = HeaderEnd(mime);
        var result = new List<(int, int)>();
        var start = 0;
        var position = 0;
        while (position < end)
        {
            var lineEnd = position;
            while (lineEnd < end && mime[lineEnd] != 0x0A)
            {
                lineEnd++;
            }

            var next = Math.Min(lineEnd + 1, mime.Length);
            var continuation = mime[position] == 0x20 || mime[position] == 0x09;
            if (!continuation && position > start)
            {
                result.Add((start, position));
                start = position;
            }

            position = next;
        }

        if (end > start)
        {
            result.Add((start, end));
        }

        return result;
    }

    private static int Colon(byte[] mime, (int Start, int End) field) =>
        Array.IndexOf(mime, (byte)0x3A, field.Start, field.End - field.Start);

    private static string? NameOf(byte[] mime, (int Start, int End) field)
    {
        var colon = Colon(mime, field);
        return colon < 0 ? null : TextUtil.LossyUtf8(mime.AsSpan(field.Start, colon - field.Start));
    }

    private static bool Matches(byte[] mime, (int Start, int End) field, string name) =>
        string.Equals(NameOf(mime, field), name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Value of the first header with this name (case-insensitive), unfolded.</summary>
    public static string? Value(byte[] mime, string name)
    {
        ArgumentNullException.ThrowIfNull(mime);
        foreach (var field in Fields(mime))
        {
            if (!Matches(mime, field, name))
            {
                continue;
            }

            var colon = Colon(mime, field);
            var text = TextUtil.LossyUtf8(mime.AsSpan(colon + 1, field.End - (colon + 1)));
            return TextUtil.TrimHorizontal(HeaderCodec.Unfold(text));
        }

        return null;
    }

    /// <summary>Adds <c>name: value</c> at the top when the header is absent.</summary>
    public static byte[] Adding(byte[] mime, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(mime);
        if (Value(mime, name) is not null)
        {
            return mime;
        }

        return [.. Encoding.UTF8.GetBytes($"{name}: {value}\r\n"), .. mime];
    }

    /// <summary>Removes the header (and its continuation lines); the same bytes when absent.</summary>
    public static byte[] Removing(byte[] mime, string name)
    {
        ArgumentNullException.ThrowIfNull(mime);
        var output = new List<byte>(mime);
        var fields = Fields(mime);
        for (var i = fields.Count - 1; i >= 0; i--)
        {
            if (Matches(mime, fields[i], name))
            {
                output.RemoveRange(fields[i].Start, fields[i].End - fields[i].Start);
            }
        }

        return [.. output];
    }

    public static byte[] Setting(byte[] mime, string name, string value) => Adding(Removing(mime, name), name, value);
}
