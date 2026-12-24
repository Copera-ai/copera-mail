using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

/// <summary>A structured condition on a message, in SQL terms (what FTS cannot express).</summary>
public abstract record SearchCondition
{
    private SearchCondition()
    {
    }

    public static SearchCondition ForLabel(string labelId) => new LabelCondition(labelId);

    /// <summary>At least one non-inline attachment.</summary>
    public static SearchCondition HasAttachment { get; } = new HasAttachmentCondition();

    /// <summary>An attachment whose file name contains the text (case-insensitive).</summary>
    public static SearchCondition Filename(string text) => new FilenameCondition(text);

    /// <summary><c>internalDate &lt; date</c></summary>
    public static SearchCondition Before(DateTimeOffset date) => new BeforeCondition(date);

    /// <summary><c>internalDate &gt;= date</c></summary>
    public static SearchCondition After(DateTimeOffset date) => new AfterCondition(date);

    /// <summary><c>sizeEstimate &gt; bytes</c></summary>
    public static SearchCondition Larger(long bytes) => new LargerCondition(bytes);

    /// <summary><c>sizeEstimate &lt; bytes</c></summary>
    public static SearchCondition Smaller(long bytes) => new SmallerCondition(bytes);

    public sealed record LabelCondition(string LabelId) : SearchCondition;

    public sealed record HasAttachmentCondition : SearchCondition;

    public sealed record FilenameCondition(string Text) : SearchCondition;

    public sealed record BeforeCondition(DateTimeOffset Date) : SearchCondition;

    public sealed record AfterCondition(DateTimeOffset Date) : SearchCondition;

    public sealed record LargerCondition(long Bytes) : SearchCondition;

    public sealed record SmallerCondition(long Bytes) : SearchCondition;
}

/// <summary>A boolean search expression over messages. A thread matches when one of its messages does.</summary>
public abstract record SearchExpression
{
    private SearchExpression()
    {
    }

    /// <summary>Matches everything.</summary>
    public static SearchExpression All { get; } = new AllExpression();

    public static SearchExpression And(IEnumerable<SearchExpression> items) => new AndExpression(items.ToValueList());

    public static SearchExpression Or(IEnumerable<SearchExpression> items) => new OrExpression(items.ToValueList());

    public static SearchExpression Not(SearchExpression inner) => new NotExpression(inner);

    public static SearchExpression OfTerm(SearchTerm term) => new TextExpression(term);

    public static SearchExpression OfCondition(SearchCondition condition) => new ConditionExpression(condition);

    public sealed record AllExpression : SearchExpression;

    public sealed record AndExpression(ValueList<SearchExpression> Items) : SearchExpression;

    public sealed record OrExpression(ValueList<SearchExpression> Items) : SearchExpression;

    public sealed record NotExpression(SearchExpression Inner) : SearchExpression;

    public sealed record TextExpression(SearchTerm Term) : SearchExpression;

    public sealed record ConditionExpression(SearchCondition Condition) : SearchExpression;
}

public sealed record SearchRequest
{
    public SearchRequest(SearchExpression expression, IReadOnlyList<AccountId>? accountIds = null, int limit = 200)
    {
        Expression = expression;
        AccountIds = accountIds?.ToValueList();
        Limit = limit;
    }

    public SearchExpression Expression { get; init; }

    /// <summary>Null: every account.</summary>
    public ValueList<AccountId>? AccountIds { get; init; }

    public int Limit { get; init; }
}

public sealed partial class MailStore
{
    /// <summary>Thread hits for the expression, newest first. User text never reaches FTS5 as syntax (every term is quoted).</summary>
    public Task<IReadOnlyList<SearchHit>> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ReadAsync(db => RunSearch(db, request), cancellationToken);
    }

    private sealed record Compiled(string Sql, IReadOnlyList<object?> Arguments);

    /// <summary>Null means "neutral" (a term with no letter or digit): it is skipped inside and/or/not.</summary>
    private static Compiled? Compile(SearchExpression expression) => expression switch
    {
        SearchExpression.AllExpression => null,
        SearchExpression.AndExpression conjunction => Join(conjunction.Items.Select(Compile).OfType<Compiled>().ToList(), " AND "),
        SearchExpression.OrExpression disjunction => Join(disjunction.Items.Select(Compile).OfType<Compiled>().ToList(), " OR "),
        SearchExpression.NotExpression negation => Compile(negation.Inner) is { } inner ? new Compiled($"NOT ({inner.Sql})", inner.Arguments) : null,
        SearchExpression.TextExpression text => CompileText(text.Term),
        SearchExpression.ConditionExpression condition => CompileCondition(condition.Condition),
        _ => throw new ArgumentOutOfRangeException(nameof(expression)),
    };

    private static Compiled? Join(List<Compiled> parts, string separator) =>
        parts.Count == 0
            ? null
            : new Compiled("(" + string.Join(separator, parts.Select(part => part.Sql)) + ")", [.. parts.SelectMany(part => part.Arguments)]);

    private static Compiled? CompileText(SearchTerm term)
    {
        if (!term.Text.EnumerateRunes().Any(rune => System.Text.Rune.IsLetter(rune) || System.Text.Rune.IsNumber(rune)))
        {
            return null;
        }

        var trigram = ContainsCjk(term.Text);
        var table = trigram ? "messages_trigram" : "messages_fts";
        if (trigram && new System.Globalization.StringInfo(term.Text).LengthInTextElements < 3)
        {
            // No trigram exists for terms shorter than 3 characters: LIKE over the (CJK-only) trigram table.
            var arguments = new List<object?>();
            var like = LikeCondition(table, term, arguments);
            return new Compiled($"m.pk IN (SELECT rowid FROM {table} WHERE {like})", arguments);
        }

        return new Compiled($"m.pk IN (SELECT rowid FROM {table} WHERE {table} MATCH ?)", [Match(term, prefixAllowed: !trigram)]);
    }

    private static Compiled CompileCondition(SearchCondition condition) => condition switch
    {
        SearchCondition.LabelCondition label => new Compiled(
            "EXISTS (SELECT 1 FROM message_labels ml WHERE ml.message_pk = m.pk AND ml.label_id = ?)", [label.LabelId]),
        SearchCondition.HasAttachmentCondition => new Compiled(
            "EXISTS (SELECT 1 FROM attachments a WHERE a.message_pk = m.pk AND a.inline = 0)", []),
        SearchCondition.FilenameCondition filename => new Compiled(
            "EXISTS (SELECT 1 FROM attachments a WHERE a.message_pk = m.pk AND a.filename LIKE ? ESCAPE '\\')",
            ["%" + EscapeLike(filename.Text) + "%"]),
        SearchCondition.BeforeCondition before => new Compiled("m.internal_date < ?", [Ms(before.Date)]),
        SearchCondition.AfterCondition after => new Compiled("m.internal_date >= ?", [Ms(after.Date)]),
        SearchCondition.LargerCondition larger => new Compiled("m.size_estimate > ?", [larger.Bytes]),
        SearchCondition.SmallerCondition smaller => new Compiled("m.size_estimate < ?", [smaller.Bytes]),
        _ => throw new ArgumentOutOfRangeException(nameof(condition)),
    };

    private static IReadOnlyList<SearchHit> RunSearch(Db db, SearchRequest request)
    {
        if (request.Limit <= 0)
        {
            return [];
        }

        var conditions = new List<string>();
        var arguments = new List<object?>();
        if (Compile(request.Expression) is { } compiled)
        {
            conditions.Add(compiled.Sql);
            arguments.AddRange(compiled.Arguments);
        }

        if (request.AccountIds is { } accounts)
        {
            if (accounts.Count == 0)
            {
                return [];
            }

            conditions.Add($"m.account_id IN ({Db.QuestionMarks(accounts.Count)})");
            arguments.AddRange(accounts.Select(id => (object?)id.Value));
        }

        arguments.Add(request.Limit);
        var sql = $"""
            SELECT m.account_id AS account_id, t.id AS thread_id, MAX(m.internal_date) AS date
            FROM messages m JOIN threads t ON t.pk = m.thread_pk
            {(conditions.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", conditions))}
            GROUP BY m.thread_pk ORDER BY date DESC, m.thread_pk DESC LIMIT ?
            """;
        return
        [
            .. db.Query(sql, [.. arguments]).Select(
                row => new SearchHit(new AccountId(row.String("account_id")), row.String("thread_id"), Date(row.Int64("date")))),
        ];
    }
}
