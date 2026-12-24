using System.Globalization;
using System.Text;
using GNative.Core.Model;

namespace GNative.Core.Search;

/// <summary>A problem the parser recovered from. Gmail never rejects a search, and neither does this parser.</summary>
public sealed record ParseDiagnostic(ParseDiagnostic.DiagnosticKind Kind, int Offset)
{
    /// <summary>What went wrong (offsets are in UTF-8 bytes).</summary>
    public abstract record DiagnosticKind
    {
        private DiagnosticKind()
        {
        }

        /// <summary><c>)</c> or <c>}</c> with no opener (ignored).</summary>
        public static DiagnosticKind StrayClose(string character) => new StrayCloseKind(character);

        /// <summary>Group never closed (closed at the end of the input); carries the expected closer.</summary>
        public static DiagnosticKind UnclosedGroup(string closer) => new UnclosedGroupKind(closer);

        /// <summary>Quote never closed (the phrase runs to the end of the input).</summary>
        public static DiagnosticKind UnterminatedQuote { get; } = new UnterminatedQuoteKind();

        /// <summary>Operator with no value (ignored).</summary>
        public static DiagnosticKind EmptyOperatorValue(string name) => new EmptyOperatorValueKind(name);

        /// <summary>Value the operator does not accept (kept as a raw operator).</summary>
        public static DiagnosticKind InvalidOperatorValue(string name, string value) => new InvalidOperatorValueKind(name, value);

        /// <summary><c>OR</c> with nothing on one side (ignored).</summary>
        public static DiagnosticKind DanglingOr { get; } = new DanglingOrKind();

        public sealed record StrayCloseKind(string Character) : DiagnosticKind;

        public sealed record UnclosedGroupKind(string Closer) : DiagnosticKind;

        public sealed record UnterminatedQuoteKind : DiagnosticKind;

        public sealed record EmptyOperatorValueKind(string Name) : DiagnosticKind;

        public sealed record InvalidOperatorValueKind(string Name, string Value) : DiagnosticKind;

        public sealed record DanglingOrKind : DiagnosticKind;
    }
}

public sealed record ParseResult(Query Query, IReadOnlyList<ParseDiagnostic> Diagnostics);

/// <summary>
/// Parses the Gmail search syntax: <c>from:</c>, <c>to:</c>, <c>cc:</c>, <c>bcc:</c>, <c>subject:</c>, <c>label:</c>, <c>in:</c>,
/// <c>is:</c>, <c>has:</c>, <c>filename:</c>, <c>category:</c>, <c>before:</c>/<c>after:</c>, <c>older_than:</c>/<c>newer_than:</c>,
/// <c>larger:</c>/<c>smaller:</c>, <c>OR</c>, <c>AND</c>, <c>-</c>, quotes, parentheses and <c>{}</c>.
///
/// <c>OR</c> binds tighter than the implicit AND (<c>a b OR c</c> is <c>a AND (b OR c)</c>); <c>-</c> binds to the next item;
/// <c>OR</c>/<c>AND</c> only count in capitals; <c>op:(a b)</c> distributes the operator over the group. The input is read by
/// extended grapheme cluster, like the Swift engine's <c>Character</c>.
/// </summary>
public static partial class QueryParser
{
    private static readonly HashSet<string> KnownOperators = new(StringComparer.Ordinal)
    {
        "from", "to", "cc", "bcc", "subject", "label", "in", "is", "has", "filename", "category", "before", "after",
        "older_than", "newer_than", "larger", "smaller", "list", "deliveredto", "rfc822msgid", "older", "newer", "size",
    };

    private static readonly Dictionary<string, Func<string, QueryTerm>> SimpleOperators = new(StringComparer.Ordinal)
    {
        ["from"] = value => QueryTerm.Address(AddressField.From, value),
        ["to"] = value => QueryTerm.Address(AddressField.To, value),
        ["cc"] = value => QueryTerm.Address(AddressField.Cc, value),
        ["bcc"] = value => QueryTerm.Address(AddressField.Bcc, value),
        ["subject"] = QueryTerm.Subject,
        ["label"] = QueryTerm.Label,
        ["in"] = value => QueryTerm.InFolder(Folder.Parse(value)),
        ["is"] = value => QueryTerm.IsFlag(Flag.Parse(value)),
        ["has"] = value => QueryTerm.Has(HasKind.Parse(value)),
        ["filename"] = QueryTerm.Filename,
        ["category"] = value => QueryTerm.InCategory(Category.Parse(value)),
    };

    public static Query Parse(string input) => ParseWithDiagnostics(input).Query;

    public static ParseResult ParseWithDiagnostics(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var parser = new Parser(input);
        var items = parser.ParseSequence(close: null);
        var expression = parser.Combine(items, parser.Offset(parser.Count));
        return new ParseResult(new Query(expression), parser.Diagnostics);
    }

    /// <summary>The grapheme clusters of <paramref name="text"/> (the Swift <c>Character</c>s).</summary>
    internal static IEnumerable<string> TextElements(string text)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            yield return (string)enumerator.Current;
        }
    }

    /// <summary>True when <paramref name="word"/> would be read back as an operator (the serializer then quotes it).</summary>
    internal static bool LooksLikeOperator(string word)
    {
        var colon = word.IndexOf(':', StringComparison.Ordinal);
        return colon >= 0 && colon + 1 < word.Length && KnownOperators.Contains(word[..colon].ToLowerInvariant());
    }

    /// <summary>Straight quotes and the curly ones macOS substitutes in text fields.</summary>
    internal static bool IsQuote(string character) => character is "\"" or "\u201C" or "\u201D";

    internal static bool IsWhitespace(string character) =>
        character.Length > 0 && Rune.IsWhiteSpace(Rune.GetRuneAt(character, 0));

    internal static bool IsWordBoundary(string character) =>
        IsWhitespace(character) || character is "(" or ")" or "{" or "}" || IsQuote(character);

    private static bool AllDigits(string text) => text.Length > 0 && text.All(character => character is >= '0' and <= '9');

    /// <summary><c>2024/03/31</c>, <c>2024-03-31</c>, <c>03/31/2024</c> (month first) or Unix seconds (9+ digits).</summary>
    internal static DateValue? ParseDate(string value)
    {
        if (AllDigits(value))
        {
            return value.Length >= 9 && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                ? DateValue.Epoch(seconds)
                : null;
        }

        var parts = value.Split('/', '-');
        if (parts.Length != 3 || !parts.All(AllDigits))
        {
            return null;
        }

        string[] ordered;
        if (parts[0].Length == 4)
        {
            ordered = [parts[0], parts[1], parts[2]];
        }
        else if (parts[2].Length == 4)
        {
            ordered = [parts[2], parts[0], parts[1]];
        }
        else
        {
            return null;
        }

        return int.TryParse(ordered[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            && int.TryParse(ordered[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            && int.TryParse(ordered[2], NumberStyles.None, CultureInfo.InvariantCulture, out var day)
            && month is >= 1 and <= 12
            && day is >= 1 and <= 31
            ? DateValue.Ymd(year, month, day)
            : null;
    }

    /// <summary><c>7d</c>, <c>2m</c>, <c>1y</c>.</summary>
    internal static (int Amount, TimeUnit Unit)? ParseRelative(string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        TimeUnit unit;
        switch (char.ToLowerInvariant(value[^1]))
        {
            case 'd':
                unit = TimeUnit.Day;
                break;
            case 'm':
                unit = TimeUnit.Month;
                break;
            case 'y':
                unit = TimeUnit.Year;
                break;
            default:
                return null;
        }

        var digits = value[..^1];
        return AllDigits(digits) && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var amount)
            ? (amount, unit)
            : null;
    }

    /// <summary><c>1000000</c>, <c>500K</c>, <c>10M</c>, <c>1G</c>.</summary>
    internal static Size? ParseSize(string value)
    {
        if (value.Length == 0)
        {
            return null;
        }

        var (digits, unit) = char.ToLowerInvariant(value[^1]) switch
        {
            'k' => (value[..^1], SizeUnit.Kilobytes),
            'm' => (value[..^1], SizeUnit.Megabytes),
            'g' => (value[..^1], SizeUnit.Gigabytes),
            _ => (value, SizeUnit.Bytes),
        };
        return AllDigits(digits) && ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var amount)
            ? new Size(amount, unit)
            : null;
    }

    private abstract record Item
    {
        private Item()
        {
        }

        public sealed record ExprItem(QueryExpr Expression) : Item;

        public sealed record OrItem(int Offset) : Item;

        public sealed record AndItem : Item;
    }

    private sealed class Parser
    {
        private readonly List<string> _chars;
        private readonly int[] _byteOffsets;
        private int _pos;

        public Parser(string input)
        {
            _chars = [.. TextElements(input)];
            _byteOffsets = new int[_chars.Count + 1];
            for (var index = 0; index < _chars.Count; index++)
            {
                _byteOffsets[index + 1] = _byteOffsets[index] + Encoding.UTF8.GetByteCount(_chars[index]);
            }
        }

        public List<ParseDiagnostic> Diagnostics { get; } = [];

        public int Count => _chars.Count;

        public int Offset(int index) => _byteOffsets[Math.Min(index, _chars.Count)];

        private string? Peek => _pos < _chars.Count ? _chars[_pos] : null;

        public List<Item> ParseSequence(string? close)
        {
            var items = new List<Item>();
            while (true)
            {
                SkipWhitespace();
                if (Peek is not { } character)
                {
                    break;
                }

                if (character == close)
                {
                    break;
                }

                if (character is ")" or "}")
                {
                    Report(ParseDiagnostic.DiagnosticKind.StrayClose(character), _pos);
                    _pos++;
                }
                else if (ParseItem() is { } item)
                {
                    items.Add(item);
                }
            }

            return items;
        }

        /// <summary><c>OR</c> groups its neighbours, and the groups join with AND.</summary>
        public QueryExpr Combine(List<Item> items, int end)
        {
            var conjuncts = new List<QueryExpr>();
            var group = new List<QueryExpr>();
            var pendingOr = false;

            void Flush()
            {
                if (group.Count > 0)
                {
                    conjuncts.Add(QueryExpr.Disjunction(group));
                }

                group = [];
            }

            foreach (var item in items)
            {
                switch (item)
                {
                    case Item.ExprItem expression:
                        if (!(pendingOr && group.Count > 0))
                        {
                            Flush();
                        }

                        group.Add(expression.Expression);
                        pendingOr = false;
                        break;
                    case Item.OrItem or:
                        if (group.Count == 0 || pendingOr)
                        {
                            Diagnostics.Add(new ParseDiagnostic(ParseDiagnostic.DiagnosticKind.DanglingOr, or.Offset));
                        }

                        if (group.Count > 0)
                        {
                            pendingOr = true;
                        }

                        break;
                    case Item.AndItem:
                        pendingOr = false;
                        Flush();
                        break;
                    default:
                        break;
                }
            }

            if (pendingOr)
            {
                Diagnostics.Add(new ParseDiagnostic(ParseDiagnostic.DiagnosticKind.DanglingOr, end));
            }

            Flush();
            return QueryExpr.Conjunction(conjuncts);
        }

        private void Report(ParseDiagnostic.DiagnosticKind kind, int index) => Diagnostics.Add(new ParseDiagnostic(kind, Offset(index)));

        private void SkipWhitespace()
        {
            while (Peek is { } character && IsWhitespace(character))
            {
                _pos++;
            }
        }

        private Item? ParseItem()
        {
            if (Peek is not { } character)
            {
                return null;
            }

            if (character == "-")
            {
                var after = _pos + 1 < _chars.Count ? _chars[_pos + 1] : null;
                if (after is null || IsWhitespace(after) || after is ")" or "}")
                {
                    _pos++; // a lone hyphen: Gmail ignores it
                    return null;
                }

                _pos++;
                return new Item.ExprItem(QueryExpr.Negation(ParsePrimary()));
            }

            if (character is "(" or "{" || IsQuote(character))
            {
                return new Item.ExprItem(ParsePrimary());
            }

            var start = _pos;
            var token = ReadBare();
            return token switch
            {
                // The offset of a loose OR is the character index (as the Swift parser records it).
                "OR" => new Item.OrItem(start),
                "AND" => new Item.AndItem(),
                _ => new Item.ExprItem(FinishBare(start, token)),
            };
        }

        private QueryExpr ParsePrimary()
        {
            switch (Peek)
            {
                case null:
                case ")":
                case "}":
                    return QueryExpr.Empty;
                case "(":
                    return ParseGroup();
                case "{":
                    return ParseOrGroup();
                case { } character when IsQuote(character):
                    var text = ReadQuoted().Trim();
                    return text.Length == 0 ? QueryExpr.Empty : QueryExpr.OfTerm(QueryTerm.Phrase(text));
                default:
                    var start = _pos;
                    return FinishBare(start, ReadBare());
            }
        }

        /// <summary>A bare word: up to whitespace, parenthesis, brace or quote. Always consumes at least one character.</summary>
        private string ReadBare()
        {
            var start = _pos;
            while (Peek is { } character && !IsWordBoundary(character))
            {
                _pos++;
            }

            if (_pos == start)
            {
                _pos++;
            }

            return string.Concat(_chars.GetRange(start, _pos - start));
        }

        /// <summary>Reads <c>"..."</c> (cursor on the opener). Without a closer it runs to the end of the input.</summary>
        private string ReadQuoted()
        {
            var open = _pos;
            _pos++;
            var start = _pos;
            while (Peek is { } character)
            {
                if (IsQuote(character))
                {
                    var text = string.Concat(_chars.GetRange(start, _pos - start));
                    _pos++;
                    return text;
                }

                _pos++;
            }

            Report(ParseDiagnostic.DiagnosticKind.UnterminatedQuote, open);
            return string.Concat(_chars.GetRange(start, _chars.Count - start));
        }

        private QueryExpr ParseGroup()
        {
            var open = _pos;
            _pos++;
            var items = ParseSequence(")");
            if (Peek == ")")
            {
                _pos++;
            }
            else
            {
                Report(ParseDiagnostic.DiagnosticKind.UnclosedGroup(")"), open);
            }

            return Combine(items, Offset(open));
        }

        private QueryExpr ParseOrGroup()
        {
            var open = _pos;
            _pos++;
            var items = ParseSequence("}");
            if (Peek == "}")
            {
                _pos++;
            }
            else
            {
                Report(ParseDiagnostic.DiagnosticKind.UnclosedGroup("}"), open);
            }

            // Inside {} every item is an alternative; loose OR and AND change nothing.
            return QueryExpr.Disjunction(items.OfType<Item.ExprItem>().Select(item => item.Expression));
        }

        private QueryExpr FinishBare(int start, string token)
        {
            var colon = token.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0)
            {
                var name = token[..colon].ToLowerInvariant();
                if (KnownOperators.Contains(name))
                {
                    return ParseOperator(start, name, token[(colon + 1)..]);
                }
            }

            return QueryExpr.OfTerm(QueryTerm.Word(token));
        }

        private QueryExpr ParseOperator(int start, string name, string rest)
        {
            if (rest.Length > 0)
            {
                return BuildTerm(start, name, rest);
            }

            switch (Peek)
            {
                case { } character when IsQuote(character):
                    return BuildTerm(start, name, ReadQuoted());
                case "(":
                    return Distribute(start, name, ParseGroup());
                case "{":
                    return Distribute(start, name, ParseOrGroup());
                default:
                    Report(ParseDiagnostic.DiagnosticKind.EmptyOperatorValue(name), start);
                    return QueryExpr.Empty;
            }
        }

        /// <summary><c>op:(a b)</c> becomes <c>op:a op:b</c>; what already is an operator stays.</summary>
        private QueryExpr Distribute(int start, string name, QueryExpr expression) => expression switch
        {
            QueryExpr.AndExpr conjunction => QueryExpr.Conjunction(conjunction.Items.Select(item => Distribute(start, name, item)).ToList()),
            QueryExpr.OrExpr disjunction => QueryExpr.Disjunction(disjunction.Items.Select(item => Distribute(start, name, item)).ToList()),
            QueryExpr.NotExpr negation => QueryExpr.Negation(Distribute(start, name, negation.Inner)),
            QueryExpr.TermExpr { Term: QueryTerm.WordTerm word } => BuildTerm(start, name, word.Text),
            QueryExpr.TermExpr { Term: QueryTerm.PhraseTerm phrase } => BuildTerm(start, name, phrase.Text),
            _ => expression,
        };

        private QueryExpr BuildTerm(int start, string name, string rawValue)
        {
            var value = rawValue.Trim();
            if (value.Length == 0)
            {
                Report(ParseDiagnostic.DiagnosticKind.EmptyOperatorValue(name), start);
                return QueryExpr.Empty;
            }

            if (SimpleOperators.TryGetValue(name, out var simple))
            {
                return QueryExpr.OfTerm(simple(value));
            }

            QueryTerm? term;
            switch (name)
            {
                case "before":
                case "after":
                    term = ParseDate(value) is { } date ? QueryTerm.OnDate(name == "before" ? DateOp.Before : DateOp.After, date) : null;
                    break;
                case "older_than":
                case "newer_than":
                    term = ParseRelative(value) is { } relative
                        ? QueryTerm.Relative(name == "older_than" ? RelativeOp.OlderThan : RelativeOp.NewerThan, relative.Amount, relative.Unit)
                        : null;
                    break;
                case "larger":
                case "smaller":
                    term = ParseSize(value) is { } size ? QueryTerm.OfSize(name == "larger" ? SizeOp.Larger : SizeOp.Smaller, size) : null;
                    break;
                default:
                    term = QueryTerm.Other(name, value);
                    break;
            }

            if (term is not null)
            {
                return QueryExpr.OfTerm(term);
            }

            Report(ParseDiagnostic.DiagnosticKind.InvalidOperatorValue(name, value), start);
            return QueryExpr.OfTerm(QueryTerm.Other(name, value));
        }
    }
}
