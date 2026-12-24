using System.Globalization;
using System.Text;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

/// <summary>The indexed columns. The names are the contract with the search layer.</summary>
public enum SearchField
{
    Subject,
    Sender,
    Recipients,
    Snippet,
    Body,
}

internal static class SearchFieldColumns
{
    public static IReadOnlyList<SearchField> All { get; } = Enum.GetValues<SearchField>();

    public static string Column(this SearchField field) => field switch
    {
        SearchField.Subject => "subject",
        SearchField.Sender => "sender",
        SearchField.Recipients => "recipients",
        SearchField.Snippet => "snippet",
        _ => "body",
    };
}

public sealed record SearchTerm
{
    public SearchTerm(string text, SearchField? field = null, bool isPrefix = false, bool isNegated = false)
    {
        Text = text;
        Field = field;
        IsPrefix = isPrefix;
        IsNegated = isNegated;
    }

    public string Text { get; init; }

    public SearchField? Field { get; init; }

    /// <summary>Match word beginnings (typing as you go). Only the word index; the trigram index already matches substrings.</summary>
    public bool IsPrefix { get; init; }

    public bool IsNegated { get; init; }
}

/// <summary>A local search. Operator parsing lives in the search layer; the store takes already-split terms (all must match).</summary>
public sealed record SearchQuery
{
    public SearchQuery(
        IReadOnlyList<SearchTerm> terms,
        IReadOnlyList<AccountId>? accountIds = null,
        string? labelId = null,
        int limit = 200)
    {
        Terms = terms.ToValueList();
        AccountIds = accountIds?.ToValueList();
        LabelId = labelId;
        Limit = limit;
    }

    public ValueList<SearchTerm> Terms { get; init; }

    /// <summary>Null: every account.</summary>
    public ValueList<AccountId>? AccountIds { get; init; }

    public string? LabelId { get; init; }

    public int Limit { get; init; }
}

public sealed partial class MailStore
{
    internal const int MaxIndexedBodyCharacters = 200_000;

    private static readonly string[] AddressColumns = ["to_json", "cc_json", "bcc_json"];

    // MARK: Indexing

    internal static bool IsCjk(Rune rune) => rune.Value switch
    {
        >= 0x2E80 and <= 0x2FDF => true,
        >= 0x3040 and <= 0x30FF => true,
        >= 0x31F0 and <= 0x31FF => true,
        >= 0x3400 and <= 0x4DBF => true,
        >= 0x4E00 and <= 0x9FFF => true,
        >= 0xAC00 and <= 0xD7AF => true,
        >= 0xF900 and <= 0xFAFF => true,
        >= 0xFF66 and <= 0xFF9F => true,
        >= 0x20000 and <= 0x323AF => true,
        _ => false,
    };

    internal static bool ContainsCjk(string text) => text.EnumerateRunes().Any(IsCjk);

    internal static void IndexMessage(Db db, long pk, Message message, string? bodyText)
    {
        var sender = JoinPresent(message.From?.Name, message.From?.Email);
        var recipients = string.Join(
            " ", message.To.Concat(message.Cc).Concat(message.Bcc).Select(address => JoinPresent(address.Name, address.Email)));
        IndexRow(db, pk, [message.Subject, sender, recipients, message.Snippet], bodyText);
    }

    private static string JoinPresent(string? first, string? second) =>
        string.Join(" ", new[] { first, second }.OfType<string>());

    /// <summary>Replaces the index rows of message <paramref name="pk"/>. <paramref name="columns"/>: subject, sender, recipients, snippet. A null body keeps the indexed one.</summary>
    internal static void IndexRow(Db db, long pk, string[] columns, string? bodyText)
    {
        var body = bodyText is not null
            ? LimitCharacters(bodyText, MaxIndexedBodyCharacters)
            : db.Scalar<string>("SELECT body FROM messages_fts WHERE rowid = ?", pk) ?? string.Empty;
        object?[] values = [pk, columns[0], columns[1], columns[2], columns[3], body];
        db.Execute("DELETE FROM messages_fts WHERE rowid = ?", pk);
        db.Execute("DELETE FROM messages_trigram WHERE rowid = ?", pk);
        const string Insert = "(rowid, subject, sender, recipients, snippet, body) VALUES (?, ?, ?, ?, ?, ?)";
        db.Execute("INSERT INTO messages_fts " + Insert, values);
        if (columns.Append(body).Any(ContainsCjk))
        {
            db.Execute("INSERT INTO messages_trigram " + Insert, values);
        }
    }

    /// <summary>The first <paramref name="maximum"/> characters (never cutting a surrogate pair in two).</summary>
    private static string LimitCharacters(string text, int maximum)
    {
        if (text.Length <= maximum)
        {
            return text;
        }

        var end = char.IsHighSurrogate(text[maximum - 1]) ? maximum - 1 : maximum;
        return text[..end];
    }

    /// <summary>
    /// Indexes the plain text of a message body (extracted from the MIME), keeping the metadata as is. The text lives only in the
    /// index; the body itself is in the disposable blob cache.
    /// </summary>
    public Task IndexBodyTextAsync(AccountId accountId, string messageId, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WriteAsync(
            db =>
            {
                var row = db.QueryOne("SELECT * FROM messages WHERE account_id = ? AND id = ?", accountId.Value, messageId)
                    ?? throw StoreException.NotFound($"message {messageId}");
                var pk = row.Int64("pk");
                var from = JoinPresent(row.StringOrNull("from_name"), row.StringOrNull("from_email"));
                var recipients = string.Join(
                    " ",
                    AddressColumns
                        .SelectMany(column => StoreJson.DecodeAddresses(row.String(column)))
                        .Select(address => JoinPresent(address.Name, address.Email)));
                IndexRow(db, pk, [row.String("subject"), from, recipients, row.String("snippet")], text);
            },
            cancellationToken);
    }

    /// <summary>Messages currently in the trigram (CJK) index. For diagnostics and tests.</summary>
    public Task<int> GetTrigramIndexedCountAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(db => (int)db.Scalar<long>("SELECT COUNT(*) FROM messages_trigram"), cancellationToken);

    // MARK: Query

    /// <summary>
    /// Thread hits, newest first (date of the newest matching message), like Gmail. All terms must match; a query with no positive
    /// term finds nothing. For OR, grouping and structured conditions use <see cref="SearchAsync(SearchRequest, CancellationToken)"/>.
    /// </summary>
    public Task<IReadOnlyList<SearchHit>> SearchAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!query.Terms.Any(term => !term.IsNegated))
        {
            return Task.FromResult<IReadOnlyList<SearchHit>>([]);
        }

        var parts = query.Terms
            .Select(term => term.IsNegated ? SearchExpression.Not(SearchExpression.OfTerm(term)) : SearchExpression.OfTerm(term))
            .ToList();
        if (query.LabelId is { } label)
        {
            parts.Add(SearchExpression.OfCondition(SearchCondition.ForLabel(label)));
        }

        return SearchAsync(new SearchRequest(SearchExpression.And(parts), query.AccountIds, query.Limit), cancellationToken);
    }

    internal static string Quote(string text) =>
        "\"" + text.Replace("\0", string.Empty, StringComparison.Ordinal).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    internal static string Match(SearchTerm term, bool prefixAllowed)
    {
        var quoted = term.IsPrefix && prefixAllowed ? $"{Quote(term.Text)} *" : Quote(term.Text);
        return term.Field is { } field ? $"({field.Column()} : {quoted})" : $"({quoted})";
    }

    internal static string EscapeLike(string text)
    {
        var escaped = new StringBuilder(text.Length + 4);
        foreach (var character in text)
        {
            if (character is '%' or '_' or '\\')
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }

    internal static string LikeCondition(string table, SearchTerm term, List<object?> arguments)
    {
        var escaped = EscapeLike(term.Text);
        var columns = term.Field is { } field ? [field] : SearchFieldColumns.All;
        var parts = columns.Select(column =>
        {
            arguments.Add("%" + escaped + "%");
            return string.Create(CultureInfo.InvariantCulture, $"{table}.{column.Column()} LIKE ? ESCAPE '\\'");
        });
        return "(" + string.Join(" OR ", parts) + ")";
    }
}
