using System.Globalization;
using System.Text;

namespace GNative.Core.Search;

internal static class QuerySerializer
{
    public enum Context
    {
        Top,
        InAnd,
        InOr,
    }

    public static void Write(QueryExpr expression, Context context, StringBuilder output)
    {
        switch (expression)
        {
            case QueryExpr.TermExpr term:
                Write(term.Term, output);
                break;
            case QueryExpr.NotExpr negation:
                output.Append('-');
                if (negation.Inner is QueryExpr.TermExpr inner)
                {
                    Write(inner.Term, output);
                }
                else
                {
                    output.Append('(');
                    Write(negation.Inner, Context.Top, output);
                    output.Append(')');
                }

                break;
            case QueryExpr.AndExpr conjunction:
                WriteGroup(conjunction.Items, " ", Context.InAnd, context == Context.InOr, output);
                break;
            case QueryExpr.OrExpr disjunction:
                WriteGroup(disjunction.Items, " OR ", Context.InOr, context == Context.InAnd, output);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(expression));
        }
    }

    private static void WriteGroup(IReadOnlyList<QueryExpr> items, string separator, Context context, bool parenthesize, StringBuilder output)
    {
        var present = items.Where(item => !item.IsEmpty).ToList();
        var wrap = present.Count > 1 && parenthesize;
        if (wrap)
        {
            output.Append('(');
        }

        for (var index = 0; index < present.Count; index++)
        {
            if (index > 0)
            {
                output.Append(separator);
            }

            Write(present[index], context, output);
        }

        if (wrap)
        {
            output.Append(')');
        }
    }

    public static void Write(QueryTerm term, StringBuilder output)
    {
        switch (term)
        {
            case QueryTerm.WordTerm word:
                WriteWord(word.Text, output);
                break;
            case QueryTerm.PhraseTerm phrase:
                WriteQuoted(phrase.Text, output);
                break;
            case QueryTerm.AddressTerm address:
                WriteOperator(address.Field.Wire(), address.Value, output);
                break;
            case QueryTerm.SubjectTerm subject:
                WriteOperator("subject", subject.Value, output);
                break;
            case QueryTerm.LabelTerm label:
                WriteOperator("label", label.Value, output);
                break;
            case QueryTerm.FolderTerm folder:
                WriteOperator("in", folder.Folder.Text, output);
                break;
            case QueryTerm.FlagTerm flag:
                WriteOperator("is", flag.Flag.Text, output);
                break;
            case QueryTerm.HasTerm has:
                WriteOperator("has", has.Kind.Text, output);
                break;
            case QueryTerm.FilenameTerm filename:
                WriteOperator("filename", filename.Value, output);
                break;
            case QueryTerm.CategoryTerm category:
                WriteOperator("category", category.Category.Text, output);
                break;
            case QueryTerm.DateTerm date:
                WriteOperator(date.Op == DateOp.Before ? "before" : "after", Format(date.Value), output);
                break;
            case QueryTerm.RelativeTerm relative:
                WriteOperator(
                    relative.Op.Wire(),
                    relative.Amount.ToString(CultureInfo.InvariantCulture) + relative.Unit.Suffix(),
                    output);
                break;
            case QueryTerm.SizeTerm size:
                WriteOperator(size.Op == SizeOp.Larger ? "larger" : "smaller", Format(size.Size), output);
                break;
            case QueryTerm.OtherTerm other:
                WriteOperator(other.Name, other.Value, output);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(term));
        }
    }

    private static string Pad(long number, int width) =>
        number.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');

    private static string Format(DateValue value) => value switch
    {
        DateValue.YmdValue ymd => $"{Pad(ymd.Year, 4)}/{Pad(ymd.Month, 2)}/{Pad(ymd.Day, 2)}",
        DateValue.EpochValue epoch => epoch.Seconds.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    private static string Format(Size size)
    {
        var suffix = size.Unit switch
        {
            SizeUnit.Kilobytes => "K",
            SizeUnit.Megabytes => "M",
            SizeUnit.Gigabytes => "G",
            _ => string.Empty,
        };
        return size.Amount.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    /// <summary>Quoted when, bare, it would be read as something else.</summary>
    private static void WriteWord(string word, StringBuilder output)
    {
        var needsQuotes = word.Length == 0
            || word.StartsWith('-')
            || word is "OR" or "AND"
            || QueryParser.TextElements(word).Any(QueryParser.IsWordBoundary)
            || QueryParser.LooksLikeOperator(word);
        if (needsQuotes)
        {
            WriteQuoted(word, output);
        }
        else
        {
            output.Append(word);
        }
    }

    /// <summary>Gmail has no escape for quotes: the ones inside the text are dropped.</summary>
    private static void WriteQuoted(string text, StringBuilder output)
    {
        output.Append('"');
        foreach (var element in QueryParser.TextElements(text))
        {
            if (!QueryParser.IsQuote(element))
            {
                output.Append(element);
            }
        }

        output.Append('"');
    }

    private static void WriteOperator(string name, string value, StringBuilder output)
    {
        output.Append(name).Append(':');
        if (value.Length == 0 || QueryParser.TextElements(value).Any(QueryParser.IsWordBoundary))
        {
            WriteQuoted(value, output);
        }
        else
        {
            output.Append(value);
        }
    }
}
