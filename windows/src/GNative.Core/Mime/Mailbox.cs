using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>An e-mail address with an optional display name.</summary>
public sealed record Mailbox
{
    public Mailbox(string address)
    {
        Name = null;
        Address = address;
    }

    /// <summary>An empty (or blank) name becomes null.</summary>
    public Mailbox(string name, string address)
    {
        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.Trim();
        Name = trimmed.Length == 0 ? null : trimmed;
        Address = address;
    }

    private static readonly System.Buffers.SearchValues<char> SpecialNameChars = System.Buffers.SearchValues.Create("()<>[]:;@\\,.\"");

    /// <summary>Display name, already decoded (RFC 2047) and unquoted.</summary>
    public string? Name { get; init; }

    public string Address { get; init; }

    /// <summary>Domain in lower case.</summary>
    public string? Domain
    {
        get
        {
            var at = Address.LastIndexOf('@');
            return at < 0 ? null : Address[(at + 1)..].ToLowerInvariant();
        }
    }

    public string DisplayName => Name ?? Address;

    /// <summary>
    /// Reads a list written like a header (<c>Ana &lt;ana@example.com&gt;, bob@example.org</c>) or typed by the user.
    /// Whatever is not an address is dropped.
    /// </summary>
    public static IReadOnlyList<Mailbox> ParseList(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return AddressParser.Parse(text.Replace('\r', ' ').Replace('\n', ' '));
    }

    /// <summary>Checks that the address can go in a header safely: a single <c>@</c>, no spaces, controls, <c>&lt;&gt;,;</c> or quotes.</summary>
    public void Validate()
    {
        var invalid = new MimeException(MimeErrorKind.InvalidAddress, Address);
        var at = Address.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == Address.Length - 1 || Address.IndexOf('@', at + 1) >= 0)
        {
            throw invalid;
        }

        foreach (var rune in Address.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control
                || (rune.IsBmp && "<>,;\"".Contains((char)rune.Value, StringComparison.Ordinal)))
            {
                throw invalid;
            }
        }
    }

    public bool SameAddress(string other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return string.Equals(Address, TextUtil.TrimHorizontal(other), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary><c>Name &lt;address&gt;</c>, with the name quoted when it has special characters.</summary>
    public override string ToString()
    {
        if (Name is null)
        {
            return Address;
        }

        if (Name.AsSpan().IndexOfAny(SpecialNameChars) >= 0)
        {
            var cleaned = Name.Replace("\\", string.Empty, StringComparison.Ordinal).Replace("\"", string.Empty, StringComparison.Ordinal);
            return $"\"{cleaned}\" <{Address}>";
        }

        return $"{Name} <{Address}>";
    }
}

/// <summary>RFC 5322 address-list reader (quoted names, comments, groups, RFC 2047 names).</summary>
internal static class AddressParser
{
    public static List<Mailbox> Parse(string text)
    {
        var result = new List<Mailbox>();
        foreach (var segment in Segments(text))
        {
            if (ReadMailbox(segment) is { } mailbox)
            {
                result.Add(mailbox);
            }
        }

        return result;
    }

    /// <summary>Unquotes and RFC 2047-decodes a display name.</summary>
    public static string DisplayName(string raw)
    {
        var text = raw.Trim();
        var (withoutComments, _) = RemoveComments(text);
        text = withoutComments.Trim();
        var sb = new StringBuilder();
        var quoted = false;
        var escaped = false;
        foreach (var c in text)
        {
            if (escaped)
            {
                sb.Append(c);
                escaped = false;
                continue;
            }

            if (quoted && c == '\\')
            {
                escaped = true;
                continue;
            }

            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            sb.Append(c);
        }

        return HeaderCodec.DecodeEncodedWords(sb.ToString()).Trim();
    }

    /// <summary>Splits at top-level commas; a group's name is dropped and its members are kept.</summary>
    private static List<string> Segments(string text)
    {
        var splitter = new Splitter();
        foreach (var c in text)
        {
            splitter.Feed(c);
        }

        splitter.Result.Add(splitter.Current.ToString());
        return splitter.Result;
    }

    private sealed class Splitter
    {
        private bool _quoted;
        private bool _angle;
        private int _comment;
        private bool _escaped;

        public List<string> Result { get; } = [];

        public StringBuilder Current { get; private set; } = new();

        public void Feed(char c)
        {
            if (_escaped)
            {
                Current.Append(c);
                _escaped = false;
            }
            else if (_quoted)
            {
                Current.Append(c);
                if (c == '\\')
                {
                    _escaped = true;
                }
                else if (c == '"')
                {
                    _quoted = false;
                }
            }
            else if (_comment > 0)
            {
                Current.Append(c);
                if (c == '(')
                {
                    _comment++;
                }
                else if (c == ')')
                {
                    _comment--;
                }
            }
            else
            {
                FeedPlain(c);
            }
        }

        private void FeedPlain(char c)
        {
            switch (c)
            {
                case '"':
                    _quoted = true;
                    Current.Append(c);
                    break;
                case '(':
                    _comment = 1;
                    Current.Append(c);
                    break;
                case '<':
                    _angle = true;
                    Current.Append(c);
                    break;
                case '>':
                    _angle = false;
                    Current.Append(c);
                    break;
                case ':' when !_angle:
                    // Group start: what came before is the group name.
                    if (ContainsAt(Current))
                    {
                        Current.Append(c);
                    }
                    else
                    {
                        Current = new StringBuilder();
                    }

                    break;
                case ',' or ';':
                    if (_angle)
                    {
                        Current.Append(c);
                    }
                    else
                    {
                        Result.Add(Current.ToString());
                        Current = new StringBuilder();
                    }

                    break;
                default:
                    Current.Append(c);
                    break;
            }
        }

        private static bool ContainsAt(StringBuilder sb)
        {
            for (var i = 0; i < sb.Length; i++)
            {
                if (sb[i] == '@')
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static Mailbox? ReadMailbox(string segment)
    {
        var text = segment.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        var open = text.LastIndexOf('<');
        if (open >= 0)
        {
            var close = text.IndexOf('>', open);
            if (close >= 0)
            {
                var address = TextUtil.TrimHorizontal(text[(open + 1)..close]);
                // Obsolete source route: "@a,@b:user@host".
                if (address.StartsWith('@'))
                {
                    var colon = address.IndexOf(':', StringComparison.Ordinal);
                    if (colon >= 0)
                    {
                        address = address[(colon + 1)..];
                    }
                }

                if (!address.Contains('@', StringComparison.Ordinal))
                {
                    return null;
                }

                return new Mailbox(DisplayName(text[..open]), address);
            }
        }

        var (stripped, comments) = RemoveComments(text);
        var tokens = TextUtil.SplitWhere(stripped, c => c is ' ' or '\t');
        var token = tokens.Find(t => t.Contains('@', StringComparison.Ordinal));
        if (token is null)
        {
            return null;
        }

        var trimmed = token.Trim('"', '<', '>');
        if (!trimmed.Contains('@', StringComparison.Ordinal))
        {
            return null;
        }

        return new Mailbox(comments.Count > 0 ? DisplayName(comments[0]) : string.Empty, trimmed);
    }

    private static (string Text, List<string> Comments) RemoveComments(string text)
    {
        var output = new StringBuilder();
        var comments = new List<string>();
        var depth = 0;
        var current = new StringBuilder();
        var quoted = false;
        var escaped = false;
        foreach (var c in text)
        {
            if (depth == 0)
            {
                // Inside a quoted string parentheses are text, not comments.
                if (escaped)
                {
                    escaped = false;
                    output.Append(c);
                    continue;
                }

                if (quoted)
                {
                    if (c == '\\')
                    {
                        escaped = true;
                    }
                    else if (c == '"')
                    {
                        quoted = false;
                    }

                    output.Append(c);
                    continue;
                }

                if (c == '"')
                {
                    quoted = true;
                    output.Append(c);
                    continue;
                }
            }

            if (c == '(')
            {
                if (depth > 0)
                {
                    current.Append(c);
                }

                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
                if (depth == 0)
                {
                    comments.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (depth > 0)
            {
                current.Append(c);
            }
            else
            {
                output.Append(c);
            }
        }

        return (output.ToString(), comments);
    }
}
