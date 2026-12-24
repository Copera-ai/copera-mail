using System.Text;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Search;

/// <summary>What the local store can evaluate of a query.</summary>
internal sealed record LocalTranslation(SearchExpression Expression, bool IsExact);

/// <summary>Account facts the translation needs.</summary>
internal sealed record TranslationContext(string? Me, IReadOnlyList<Label> Labels, DateTimeOffset Now, TimeZoneInfo TimeZone);

/// <summary>Maps the Gmail query tree to a store expression (FTS for text, SQL conditions for the rest).</summary>
internal sealed class LocalTranslator
{
    private static readonly Dictionary<string, string> SystemLabels = new(StringComparer.Ordinal)
    {
        ["inbox"] = SystemLabel.Inbox,
        ["sent"] = SystemLabel.Sent,
        ["drafts"] = SystemLabel.Draft,
        ["draft"] = SystemLabel.Draft,
        ["trash"] = SystemLabel.Trash,
        ["spam"] = SystemLabel.Spam,
        ["starred"] = SystemLabel.Starred,
        ["important"] = SystemLabel.Important,
        ["unread"] = SystemLabel.Unread,
    };

    private readonly TranslationContext _context;
    private bool _isExact = true;

    private LocalTranslator(TranslationContext context)
    {
        _context = context;
    }

    public static LocalTranslation Translate(Query query, TranslationContext context)
    {
        var translator = new LocalTranslator(context);
        var expression = translator.Translate(query.Expression);
        return new LocalTranslation(expression, translator._isExact);
    }

    /// <summary><c>label:</c> takes a name with spaces written as hyphens (or an id): find the label id.</summary>
    public string ResolveLabel(string value)
    {
        var normalized = Normalize(value);
        if (SystemLabels.TryGetValue(normalized, out var id))
        {
            return id;
        }

        var match = _context.Labels.FirstOrDefault(label => label.Id == value || Normalize(label.Name) == normalized);
        return match?.Id ?? value;
    }

    public static string Normalize(string name)
    {
        var output = new StringBuilder();
        foreach (var element in QueryParser.TextElements(name.ToLowerInvariant()))
        {
            output.Append(QueryParser.IsWhitespace(element) || element == "/" ? "-" : element);
        }

        return output.ToString();
    }

    private SearchExpression Translate(QueryExpr expression) => expression switch
    {
        QueryExpr.AndExpr conjunction => SearchExpression.And(conjunction.Items.Select(Translate).ToList()),
        QueryExpr.OrExpr disjunction => SearchExpression.Or(disjunction.Items.Select(Translate).ToList()),
        QueryExpr.NotExpr negation => SearchExpression.Not(Translate(negation.Inner)),
        QueryExpr.TermExpr term => Translate(term.Term) ?? Unsupported(),
        _ => throw new ArgumentOutOfRangeException(nameof(expression)),
    };

    /// <summary>An ignored condition matches everything locally (and flags the result as not exact).</summary>
    private SearchExpression Unsupported()
    {
        _isExact = false;
        return SearchExpression.All;
    }

    private static SearchExpression Label(string id) => SearchExpression.OfCondition(SearchCondition.ForLabel(id));

    private SearchExpression? Translate(QueryTerm term)
    {
        switch (term)
        {
            case QueryTerm.WordTerm word:
                return TextTerm(word.Text.TrimStart('+'), null);
            case QueryTerm.PhraseTerm phrase:
                return TextTerm(phrase.Text.TrimStart('+'), null);
            case QueryTerm.SubjectTerm subject:
                return TextTerm(subject.Value, SearchField.Subject);
            case QueryTerm.AddressTerm address:
                return Address(address.Field, address.Value);
            case QueryTerm.LabelTerm label:
                return Label(ResolveLabel(label.Value));
            case QueryTerm.FolderTerm folder:
                return Translate(folder.Folder);
            case QueryTerm.FlagTerm flag:
                return Translate(flag.Flag);
            case QueryTerm.HasTerm has:
                return has.Kind.Kind == HasKindValue.Attachment && has.Kind.IsKnown ? SearchExpression.OfCondition(SearchCondition.HasAttachment) : null;
            case QueryTerm.FilenameTerm filename:
                return SearchExpression.OfCondition(SearchCondition.Filename(filename.Value));
            case QueryTerm.CategoryTerm category:
                return Label("CATEGORY_" + CategoryLabel(category.Category));
            case QueryTerm.DateTerm date:
                return DateOf(date.Value) is { } boundary
                    ? SearchExpression.OfCondition(date.Op == DateOp.Before ? SearchCondition.Before(boundary) : SearchCondition.After(boundary))
                    : null;
            case QueryTerm.RelativeTerm relative:
                return Relative(relative.Op, relative.Amount, relative.Unit);
            case QueryTerm.SizeTerm size:
                var bytes = (long)Math.Min(size.Size.Bytes, long.MaxValue);
                return SearchExpression.OfCondition(size.Op == SizeOp.Larger ? SearchCondition.Larger(bytes) : SearchCondition.Smaller(bytes));
            default:
                return null;
        }
    }

    private static SearchExpression TextTerm(string value, SearchField? field) =>
        SearchExpression.OfTerm(new SearchTerm(value, field));

    private SearchExpression? Address(AddressField field, string value)
    {
        var address = value;
        if (string.Equals(value, "me", StringComparison.OrdinalIgnoreCase))
        {
            if (_context.Me is null)
            {
                return null;
            }

            address = _context.Me;
        }

        if (field == AddressField.From)
        {
            return TextTerm(address, SearchField.Sender);
        }

        _isExact = false; // To, Cc and Bcc share one indexed column
        return TextTerm(address, SearchField.Recipients);
    }

    private SearchExpression? Translate(Folder folder) => folder.Kind switch
    {
        FolderKind.Inbox => Label(SystemLabel.Inbox),
        FolderKind.Sent => Label(SystemLabel.Sent),
        FolderKind.Drafts => Label(SystemLabel.Draft),
        FolderKind.Trash => Label(SystemLabel.Trash),
        FolderKind.Spam => Label(SystemLabel.Spam),
        FolderKind.Starred => Label(SystemLabel.Starred),
        FolderKind.Important => Label(SystemLabel.Important),
        FolderKind.Chats => Label("CHAT"),
        FolderKind.Anywhere => SearchExpression.All,
        FolderKind.Snoozed or FolderKind.Scheduled => null,
        FolderKind.Other => Label(ResolveLabel(folder.OtherText ?? string.Empty)),
        _ => null,
    };

    private static SearchExpression? Translate(Flag flag) => flag.Kind switch
    {
        FlagKind.Unread => Label(SystemLabel.Unread),
        FlagKind.Read => SearchExpression.Not(Label(SystemLabel.Unread)),
        FlagKind.Starred => Label(SystemLabel.Starred),
        FlagKind.Important => Label(SystemLabel.Important),
        _ => null,
    };

    private static string CategoryLabel(Category category) =>
        category is { Kind: CategoryKind.Primary, IsKnown: true } ? "PERSONAL" : category.Text.ToUpperInvariant();

    private DateTimeOffset? DateOf(DateValue value)
    {
        switch (value)
        {
            case DateValue.EpochValue epoch:
                return DateTimeOffset.FromUnixTimeSeconds(epoch.Seconds);
            case DateValue.YmdValue ymd:
                try
                {
                    // Lenient like a calendar: day 31 of a 30-day month rolls into the next.
                    var local = new DateTime(ymd.Year, ymd.Month, 1, 0, 0, 0, DateTimeKind.Unspecified).AddDays(ymd.Day - 1);
                    return ToOffset(local);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return null;
                }

            default:
                return null;
        }
    }

    private DateTimeOffset ToOffset(DateTime local)
    {
        if (_context.TimeZone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(local, _context.TimeZone.GetUtcOffset(local));
    }

    private SearchExpression? Relative(RelativeOp op, int amount, TimeUnit unit)
    {
        try
        {
            var local = TimeZoneInfo.ConvertTime(_context.Now, _context.TimeZone).DateTime;
            var shifted = unit switch
            {
                TimeUnit.Day => local.AddDays(-amount),
                TimeUnit.Month => local.AddMonths(-amount),
                _ => local.AddYears(-amount),
            };
            var boundary = ToOffset(shifted);
            return SearchExpression.OfCondition(op == RelativeOp.OlderThan ? SearchCondition.Before(boundary) : SearchCondition.After(boundary));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
