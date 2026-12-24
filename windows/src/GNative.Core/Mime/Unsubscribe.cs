using System.Text;

namespace GNative.Core.Mime;

/// <summary>A <c>mailto:</c> unsubscribe target (<c>mailto:address?subject=...&amp;body=...</c>).</summary>
/// <param name="Address">The recipient address.</param>
/// <param name="Subject">The subject to use, when the target gives one.</param>
/// <param name="Body">The body to use, when the target gives one.</param>
public sealed record MailtoTarget(string Address, string? Subject = null, string? Body = null);

/// <summary>The ways a message offers to leave a list, from the most convenient to the least.</summary>
public sealed record Unsubscribe
{
    /// <summary>
    /// The <c>https:</c> URL that takes a <c>POST</c> with <c>List-Unsubscribe=One-Click</c> (RFC 8058: the message must also carry
    /// <c>List-Unsubscribe-Post: List-Unsubscribe=One-Click</c>).
    /// </summary>
    public Uri? OneClick { get; init; }

    /// <summary>The <c>mailto:</c> to send an unsubscribe message to.</summary>
    public MailtoTarget? Mailto { get; init; }

    /// <summary>An <c>http(s):</c> page to open in the browser.</summary>
    public Uri? Http { get; init; }

    public bool IsEmpty => OneClick is null && Mailto is null && Http is null;

    /// <summary>Reads <c>List-Unsubscribe</c> and <c>List-Unsubscribe-Post</c> (RFC 2369 and RFC 8058); null when the message offers no way out.</summary>
    public static Unsubscribe? Parse(MessageHeaders headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        if (headers.ListUnsubscribe is not { } value)
        {
            return null;
        }

        var oneClickAllowed = headers.ListUnsubscribePost?.Contains("list-unsubscribe=one-click", StringComparison.OrdinalIgnoreCase) == true;
        var result = new Unsubscribe();
        foreach (var item in Bracketed(value))
        {
            if (ParseMailto(item) is { } mailto)
            {
                result = result.Mailto is null ? result with { Mailto = mailto } : result;
                continue;
            }

            if (!Uri.TryCreate(item, UriKind.Absolute, out var url)
                || !(url.Scheme is "http" or "https")
                || url.Host.Length == 0)
            {
                continue;
            }

            if (result.Http is null)
            {
                if (oneClickAllowed && url.Scheme == "https" && result.OneClick is null)
                {
                    result = result with { OneClick = url };
                }

                result = result with { Http = url };
            }
        }

        return result.IsEmpty ? null : result;
    }

    /// <summary>Decodes <c>%XX</c> (and <c>+</c> as space, as in forms); invalid sequences stay as they are.</summary>
    internal static string PercentDecode(string value)
    {
        var input = Encoding.UTF8.GetBytes(value);
        var output = new List<byte>(input.Length);
        var index = 0;
        while (index < input.Length)
        {
            var b = input[index];
            if (b == 0x25 && index + 2 < input.Length
                && HeaderCodec.HexValue(input[index + 1]) is { } high && HeaderCodec.HexValue(input[index + 2]) is { } low)
            {
                output.Add((byte)((high << 4) | low));
                index += 3;
            }
            else
            {
                output.Add(b == 0x2B ? (byte)0x20 : b);
                index++;
            }
        }

        return TextUtil.LossyUtf8([.. output]);
    }

    private static MailtoTarget? ParseMailto(string target)
    {
        if (target.Length < 7 || !target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = target[7..];
        var question = rest.IndexOf('?', StringComparison.Ordinal);
        var addressPart = question < 0 ? rest : rest[..question];
        var query = question < 0 ? string.Empty : rest[(question + 1)..];
        var comma = addressPart.IndexOf(',', StringComparison.Ordinal);
        var first = comma < 0 ? addressPart : addressPart[..comma];
        var address = PercentDecode(first).Trim();
        if (!address.Contains('@', StringComparison.Ordinal) || address.Any(char.IsWhiteSpace))
        {
            return null;
        }

        var mailto = new MailtoTarget(address);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            var decoded = PercentDecode(pair[(equals + 1)..]);
            switch (pair[..equals].ToLowerInvariant())
            {
                case "subject":
                    mailto = mailto with { Subject = decoded };
                    break;
                case "body":
                    mailto = mailto with { Body = decoded };
                    break;
            }
        }

        return mailto;
    }

    /// <summary>The items between <c>&lt;&gt;</c> of the value, in order.</summary>
    private static List<string> Bracketed(string value)
    {
        var output = new List<string>();
        var position = 0;
        while (true)
        {
            var open = value.IndexOf('<', position);
            if (open < 0)
            {
                break;
            }

            var close = value.IndexOf('>', open + 1);
            if (close < 0)
            {
                break;
            }

            output.Add(value[(open + 1)..close].Trim());
            position = close + 1;
        }

        return output;
    }
}
