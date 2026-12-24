using GNative.Core.Model;

namespace GNative.Core.Search;

/// <summary>Operator field of <c>from:</c>, <c>to:</c>, <c>cc:</c> and <c>bcc:</c>.</summary>
public enum AddressField
{
    From,
    To,
    Cc,
    Bcc,
}

internal static class AddressFieldNames
{
    public static string Wire(this AddressField field) => field switch
    {
        AddressField.From => "from",
        AddressField.To => "to",
        AddressField.Cc => "cc",
        _ => "bcc",
    };
}

/// <summary>Shared lookup of the keyword operators (<c>in:</c>, <c>is:</c>, <c>has:</c>, <c>category:</c>): the known values, or the text as typed.</summary>
internal static class Keywords
{
    /// <summary>Case-insensitive; an unknown value keeps its original text.</summary>
    public static (TKind Kind, string? Other) Parse<TKind>(string text, IReadOnlyList<(string Text, TKind Kind)> known, TKind otherKind)
    {
        var lower = text.ToLowerInvariant();
        foreach (var (name, kind) in known)
        {
            if (name == lower)
            {
                return (kind, null);
            }
        }

        return (otherKind, text);
    }

    public static string Text<TKind>(TKind kind, string? other, IReadOnlyList<(string Text, TKind Kind)> known)
        where TKind : struct, Enum
    {
        if (other is not null)
        {
            return other;
        }

        foreach (var (name, candidate) in known)
        {
            if (EqualityComparer<TKind>.Default.Equals(candidate, kind))
            {
                return name;
            }
        }

        return string.Empty;
    }
}

public enum DateOp
{
    Before,
    After,
}

/// <summary>A date operand: year/month/day, or Unix seconds.</summary>
public abstract record DateValue
{
    private DateValue()
    {
    }

    public static DateValue Ymd(int year, int month, int day) => new YmdValue(year, month, day);

    /// <summary>Seconds since the Unix epoch.</summary>
    public static DateValue Epoch(long seconds) => new EpochValue(seconds);

    public sealed record YmdValue(int Year, int Month, int Day) : DateValue;

    public sealed record EpochValue(long Seconds) : DateValue;
}

public enum RelativeOp
{
    OlderThan,
    NewerThan,
}

internal static class RelativeOpNames
{
    public static string Wire(this RelativeOp op) => op == RelativeOp.OlderThan ? "older_than" : "newer_than";
}

public enum TimeUnit
{
    Day,
    Month,
    Year,
}

internal static class TimeUnitNames
{
    public static char Suffix(this TimeUnit unit) => unit switch
    {
        TimeUnit.Day => 'd',
        TimeUnit.Month => 'm',
        _ => 'y',
    };
}

public enum SizeOp
{
    Larger,
    Smaller,
}

public enum SizeUnit
{
    Bytes,
    Kilobytes,
    Megabytes,
    Gigabytes,
}

public readonly record struct Size(ulong Amount, SizeUnit Unit)
{
    /// <summary>1024-based, saturating.</summary>
    public ulong Bytes
    {
        get
        {
            var factor = Unit switch
            {
                SizeUnit.Kilobytes => 1UL << 10,
                SizeUnit.Megabytes => 1UL << 20,
                SizeUnit.Gigabytes => 1UL << 30,
                _ => 1UL,
            };
            var product = (UInt128)Amount * factor;
            return product > ulong.MaxValue ? ulong.MaxValue : (ulong)product;
        }
    }
}

/// <summary>One term of a search.</summary>
public abstract record QueryTerm
{
    private QueryTerm()
    {
    }

    public static QueryTerm Word(string text) => new WordTerm(text);

    public static QueryTerm Phrase(string text) => new PhraseTerm(text);

    public static QueryTerm Address(AddressField field, string value) => new AddressTerm(field, value);

    public static QueryTerm Subject(string value) => new SubjectTerm(value);

    public static QueryTerm Label(string value) => new LabelTerm(value);

    public static QueryTerm InFolder(Folder folder) => new FolderTerm(folder);

    public static QueryTerm IsFlag(Flag flag) => new FlagTerm(flag);

    public static QueryTerm Has(HasKind kind) => new HasTerm(kind);

    public static QueryTerm Filename(string value) => new FilenameTerm(value);

    public static QueryTerm InCategory(Category category) => new CategoryTerm(category);

    public static QueryTerm OnDate(DateOp op, DateValue value) => new DateTerm(op, value);

    public static QueryTerm Relative(RelativeOp op, int amount, TimeUnit unit) => new RelativeTerm(op, amount, unit);

    public static QueryTerm OfSize(SizeOp op, Size size) => new SizeTerm(op, size);

    /// <summary>An operator this model does not interpret, kept as typed and sent to the server untouched.</summary>
    public static QueryTerm Other(string name, string value) => new OtherTerm(name, value);

    /// <summary>The term as Gmail writes it.</summary>
    public string GmailString
    {
        get
        {
            var output = new System.Text.StringBuilder();
            QuerySerializer.Write(this, output);
            return output.ToString();
        }
    }

    public sealed record WordTerm(string Text) : QueryTerm;

    public sealed record PhraseTerm(string Text) : QueryTerm;

    public sealed record AddressTerm(AddressField Field, string Value) : QueryTerm;

    public sealed record SubjectTerm(string Value) : QueryTerm;

    public sealed record LabelTerm(string Value) : QueryTerm;

    public sealed record FolderTerm(Folder Folder) : QueryTerm;

    public sealed record FlagTerm(Flag Flag) : QueryTerm;

    public sealed record HasTerm(HasKind Kind) : QueryTerm;

    public sealed record FilenameTerm(string Value) : QueryTerm;

    public sealed record CategoryTerm(Category Category) : QueryTerm;

    public sealed record DateTerm(DateOp Op, DateValue Value) : QueryTerm;

    public sealed record RelativeTerm(RelativeOp Op, int Amount, TimeUnit Unit) : QueryTerm;

    public sealed record SizeTerm(SizeOp Op, Size Size) : QueryTerm;

    public sealed record OtherTerm(string Name, string Value) : QueryTerm;
}

/// <summary>
/// Boolean tree of a Gmail search: <c>And</c> (juxtaposition), <c>Or</c> (<c>OR</c>, <c>{}</c>), <c>Not</c> (prefix <c>-</c>) and terms.
/// Build it with the static constructors, which flatten nested groups of the same kind and drop empty items.
/// </summary>
public abstract record QueryExpr
{
    private QueryExpr()
    {
    }

    public static QueryExpr Empty { get; } = new AndExpr(ValueList<QueryExpr>.Empty);

    public bool IsEmpty => this is AndExpr { Items.Count: 0 };

    public static QueryExpr OfTerm(QueryTerm term) => new TermExpr(term);

    public static QueryExpr Conjunction(IEnumerable<QueryExpr> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var flat = new List<QueryExpr>();
        foreach (var item in items)
        {
            if (item is AndExpr inner)
            {
                flat.AddRange(inner.Items);
            }
            else
            {
                flat.Add(item);
            }
        }

        return flat.Count switch
        {
            0 => Empty,
            1 => flat[0],
            _ => new AndExpr(flat.ToValueList()),
        };
    }

    public static QueryExpr Disjunction(IEnumerable<QueryExpr> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var flat = new List<QueryExpr>();
        foreach (var item in items.Where(item => !item.IsEmpty))
        {
            if (item is OrExpr inner)
            {
                flat.AddRange(inner.Items);
            }
            else
            {
                flat.Add(item);
            }
        }

        return flat.Count switch
        {
            0 => Empty,
            1 => flat[0],
            _ => new OrExpr(flat.ToValueList()),
        };
    }

    /// <summary>A plain negation node (the tests build trees with it); <see cref="Negation"/> is the simplifying constructor.</summary>
    public static QueryExpr NotOf(QueryExpr inner) => new NotExpr(inner);

    /// <summary><c>-(-x)</c> is <c>x</c>; negating nothing is nothing.</summary>
    public static QueryExpr Negation(QueryExpr expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (expression is NotExpr negated)
        {
            return negated.Inner;
        }

        return expression.IsEmpty ? expression : new NotExpr(expression);
    }

    /// <summary>Plain tree nodes for building expectations.</summary>
    public static QueryExpr AndOf(params QueryExpr[] items) => new AndExpr(items.ToValueList());

    public static QueryExpr OrOf(params QueryExpr[] items) => new OrExpr(items.ToValueList());

    /// <summary>
    /// The Gmail search string for this tree (canonical form, not what the user typed): <c>{a b}</c> becomes <c>a OR b</c>,
    /// <c>op:(a b)</c> becomes <c>op:a op:b</c>, operators are lowercase, and mixed AND/OR always get parentheses. Parsing the output
    /// gives the same tree.
    /// </summary>
    public string GmailString
    {
        get
        {
            var output = new System.Text.StringBuilder();
            QuerySerializer.Write(this, QuerySerializer.Context.Top, output);
            return output.ToString();
        }
    }

    /// <summary>True when the query has an <c>in:</c> term anywhere (it then decides the folder, not the scope).</summary>
    public bool HasFolderTerm => this switch
    {
        AndExpr conjunction => conjunction.Items.Any(item => item.HasFolderTerm),
        OrExpr disjunction => disjunction.Items.Any(item => item.HasFolderTerm),
        NotExpr negation => negation.Inner.HasFolderTerm,
        TermExpr term => term.Term is QueryTerm.FolderTerm,
        _ => false,
    };

    /// <summary>Terms that should be highlighted in the subject: plain text and subject values, outside negations.</summary>
    public IReadOnlyList<string> HighlightTerms
    {
        get
        {
            var found = new List<string>();
            CollectHighlights(negated: false, found);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return [.. found.Where(text => seen.Add(text.ToLowerInvariant()))];
        }
    }

    private void CollectHighlights(bool negated, List<string> output)
    {
        switch (this)
        {
            case AndExpr conjunction:
                foreach (var item in conjunction.Items)
                {
                    item.CollectHighlights(negated, output);
                }

                break;
            case OrExpr disjunction:
                foreach (var item in disjunction.Items)
                {
                    item.CollectHighlights(negated, output);
                }

                break;
            case NotExpr negation:
                negation.Inner.CollectHighlights(!negated, output);
                break;
            case TermExpr term when !negated:
                switch (term.Term)
                {
                    case QueryTerm.WordTerm word:
                        output.Add(word.Text.TrimStart('+'));
                        break;
                    case QueryTerm.PhraseTerm phrase:
                        output.Add(phrase.Text);
                        break;
                    case QueryTerm.SubjectTerm subject:
                        output.Add(subject.Value);
                        break;
                    default:
                        break;
                }

                break;
            default:
                break;
        }
    }

    public sealed record AndExpr(ValueList<QueryExpr> Items) : QueryExpr;

    public sealed record OrExpr(ValueList<QueryExpr> Items) : QueryExpr;

    public sealed record NotExpr(QueryExpr Inner) : QueryExpr;

    public sealed record TermExpr(QueryTerm Term) : QueryExpr;
}

/// <summary>A parsed search. An empty query matches everything.</summary>
public sealed record Query(QueryExpr Expression)
{
    public Query()
        : this(QueryExpr.Empty)
    {
    }

    public bool IsEmpty => Expression.IsEmpty;

    /// <summary>The <c>q</c> for <c>threads.list</c>.</summary>
    public string GmailString => Expression.GmailString;
}
