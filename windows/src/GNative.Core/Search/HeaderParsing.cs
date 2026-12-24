using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GNative.Core.Model;

namespace GNative.Core.Search;

/// <summary>
/// The header readers a thread mapper needs (the Swift <c>GmailThreadMapper</c>'s string half): a minimal RFC 5322 address list and
/// the RFC 2822 date. The full MIME address parser lives in the MIME layer; this one only reads what Gmail's metadata returns.
/// </summary>
public static partial class HeaderParsing
{
    private static readonly string[] DateFormats =
    [
        "ddd, d MMM yyyy HH:mm:ss zzz",
        "d MMM yyyy HH:mm:ss zzz",
        "ddd, d MMM yyyy HH:mm zzz",
    ];

    /// <summary>A minimal RFC 5322 address-list reader: <c>Name &lt;a@b&gt;</c>, <c>"Last, First" &lt;a@b&gt;</c>, bare <c>a@b</c>, comma separated.</summary>
    public static IReadOnlyList<EmailAddress> ParseAddresses(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var pieces = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var depth = 0;
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    inQuotes = !inQuotes;
                    current.Append(character);
                    break;
                case '<':
                    depth++;
                    current.Append(character);
                    break;
                case '>':
                    depth = Math.Max(0, depth - 1);
                    current.Append(character);
                    break;
                case ',' when !inQuotes && depth == 0:
                    pieces.Add(current.ToString());
                    current.Clear();
                    break;
                default:
                    current.Append(character);
                    break;
            }
        }

        pieces.Add(current.ToString());
        return [.. pieces.Select(ParseAddress).OfType<EmailAddress>()];
    }

    private static EmailAddress? ParseAddress(string piece)
    {
        var text = piece.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        var open = text.LastIndexOf('<');
        var close = text.LastIndexOf('>');
        if (open >= 0 && close > open)
        {
            var email = text[(open + 1)..close].Trim(' ', '\t');
            var name = text[..open].Trim(' ', '\t');
            if (name.Length >= 2 && name.StartsWith('"') && name.EndsWith('"'))
            {
                name = name[1..^1];
            }

            return email.Length == 0 ? null : new EmailAddress(email, name.Length == 0 ? null : name);
        }

        return text.Contains('@', StringComparison.Ordinal) ? new EmailAddress(text) : null;
    }

    /// <summary>An RFC 2822 date (a trailing <c>(UTC)</c> comment is ignored); null when it is none.</summary>
    public static DateTimeOffset? ParseDate(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var cleaned = TrailingComment().Replace(value, string.Empty).Trim();
        cleaned = OffsetWithoutColon().Replace(cleaned, "${sign}${hours}:${minutes}");
        return DateTimeOffset.TryParseExact(cleaned, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    [GeneratedRegex(@"\s*\(.*\)\s*$")]
    private static partial Regex TrailingComment();

    [GeneratedRegex(@"(?<sign>[+-])(?<hours>\d{2})(?<minutes>\d{2})$")]
    private static partial Regex OffsetWithoutColon();
}
