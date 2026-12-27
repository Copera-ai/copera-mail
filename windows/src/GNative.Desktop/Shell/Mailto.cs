using System.Globalization;
using System.Text;

namespace GNative.Desktop.Shell;

/// <summary>What a <c>mailto:</c> link asks the composer to start with.</summary>
public sealed record MailtoDraft : IEquatable<MailtoDraft>
{
    public IReadOnlyList<string> To { get; init; } = [];

    public IReadOnlyList<string> Cc { get; init; } = [];

    public IReadOnlyList<string> Bcc { get; init; } = [];

    public string Subject { get; init; } = string.Empty;

    public string Body { get; init; } = string.Empty;

    public bool Equals(MailtoDraft? other) =>
        other is not null && To.SequenceEqual(other.To) && Cc.SequenceEqual(other.Cc) && Bcc.SequenceEqual(other.Bcc)
        && Subject == other.Subject && Body == other.Body;

    public override int GetHashCode() => HashCode.Combine(string.Join('\n', To), string.Join('\n', Cc), string.Join('\n', Bcc), Subject, Body);
}

/// <summary>
/// Parses <c>mailto:</c> links (RFC 6068): the path and <c>to=</c> are recipients, <c>cc</c>, <c>bcc</c>, <c>subject</c> and <c>body</c>
/// are percent-decoded, other headers are ignored. A line break in the subject is dropped, so a link cannot smuggle in another header.
/// Windows hands the link over as a command-line argument, so this works on the text, never on <see cref="Uri"/> (which rewrites it).
/// </summary>
public static class MailtoParser
{
    private const string Scheme = "mailto:";

    /// <summary>A link longer than this is not a mail link (the command line itself stops at 32,767 characters).</summary>
    public const int MaxLength = 32_768;

    public static MailtoDraft? Parse(string? url)
    {
        if (url is null || url.Length > MaxLength || !url.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = url[Scheme.Length..];
        if (rest.StartsWith("//", StringComparison.Ordinal))
        {
            rest = rest[2..];
        }

        var question = rest.IndexOf('?', StringComparison.Ordinal);
        var path = question < 0 ? rest : rest[..question];
        var to = Addresses(Decode(path)).ToList();
        var cc = new List<string>();
        var bcc = new List<string>();
        var subject = string.Empty;
        var body = string.Empty;
        if (question >= 0)
        {
            foreach (var pair in rest[(question + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=', StringComparison.Ordinal);
                if (equals < 0)
                {
                    continue;
                }

                var name = Decode(pair[..equals]).ToUpperInvariant();
                var value = Decode(pair[(equals + 1)..]);
                switch (name)
                {
                    case "TO":
                        to.AddRange(Addresses(value));
                        break;
                    case "CC":
                        cc.AddRange(Addresses(value));
                        break;
                    case "BCC":
                        bcc.AddRange(Addresses(value));
                        break;
                    case "SUBJECT":
                        subject = value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace('\n', ' ');
                        break;
                    case "BODY":
                        body = value.Replace("\r\n", "\n", StringComparison.Ordinal);
                        break;
                    default:
                        break;
                }
            }
        }

        return new MailtoDraft { To = to, Cc = cc, Bcc = bcc, Subject = subject, Body = body };
    }

    /// <summary>
    /// The first <c>mailto:</c> argument of a launch (a link clicked in the browser starts <c>copera-mail.exe "mailto:..."</c>), or null.
    /// </summary>
    public static MailtoDraft? FromArguments(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments.Select(argument => argument.Trim('"')).Where(IsMailto).Select(Parse).FirstOrDefault(draft => draft is not null);
    }

    /// <summary>The same for a command-line string as the app model hands it (arguments split on spaces, quotes keep spaces together).</summary>
    public static MailtoDraft? FromCommandLine(string? commandLine) => commandLine is null ? null : FromArguments(Tokens(commandLine));

    public static bool IsMailto(string text) => text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The body as the composer wants it: paragraphs on blank lines, line breaks inside a paragraph, markup escaped
    /// (the text of a link is never HTML).
    /// </summary>
    public static string BodyHtml(string plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        var paragraphs = plain.Split("\n\n").Select(paragraph =>
        {
            var escaped = paragraph.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
                .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal);
            return "<p>" + escaped + "</p>";
        });
        return string.Concat(paragraphs);
    }

    private static IEnumerable<string> Tokens(string commandLine)
    {
        var token = new StringBuilder();
        var quoted = false;
        foreach (var character in commandLine)
        {
            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (character == ' ' && !quoted)
            {
                if (token.Length > 0)
                {
                    yield return token.ToString();
                    _ = token.Clear();
                }
            }
            else
            {
                _ = token.Append(character);
            }
        }

        if (token.Length > 0)
        {
            yield return token.ToString();
        }
    }

    /// <summary>Percent-decoding as UTF-8; text that is not valid percent-encoding stays as it is (a <c>+</c> is a plus).</summary>
    private static string Decode(string text)
    {
        if (!text.Contains('%', StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        var pending = new List<byte>();
        var strict = new UTF8Encoding(false, true);
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '%')
            {
                if (!Flush(pending, result, strict))
                {
                    return text;
                }

                _ = result.Append(text[index]);
                continue;
            }

            if (index + 2 >= text.Length
                || !byte.TryParse(text.AsSpan(index + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            {
                return text;
            }

            pending.Add(value);
            index += 2;
        }

        return Flush(pending, result, strict) ? result.ToString() : text;
    }

    private static bool Flush(List<byte> pending, StringBuilder result, UTF8Encoding strict)
    {
        if (pending.Count == 0)
        {
            return true;
        }

        try
        {
            _ = result.Append(strict.GetString([.. pending]));
            pending.Clear();
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>
    /// Addresses of a comma list. One with a control character (a decoded line break) is dropped: a link cannot add a header
    /// through a recipient either.
    /// </summary>
    private static IEnumerable<string> Addresses(string text) =>
        text.Split(',').Select(part => part.Trim(' ', '\t')).Where(part => part.Length > 0 && !part.Any(char.IsControl));
}
