using System.Globalization;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Search;

/// <summary>The folder a search starts from.</summary>
public enum SearchMailbox
{
    /// <summary>Only the Inbox, unless the query has an <c>in:</c> operator.</summary>
    Inbox,

    /// <summary>Everything except Spam and Trash, unless the query has an <c>in:</c> operator.</summary>
    AllMail,
}

/// <summary>Which accounts a search covers.</summary>
public abstract record AccountSelection
{
    private AccountSelection()
    {
    }

    /// <summary>Unified search: every account the store knows.</summary>
    public static AccountSelection All { get; } = new AllAccounts();

    public static AccountSelection ForAccount(AccountId account) => new SingleAccount(account);

    /// <summary>Unified search over a set of accounts (a saved view): results only come from the ones the store knows.</summary>
    public static AccountSelection Subset(IEnumerable<AccountId> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        return new SubsetAccounts(accounts.ToHashSet());
    }

    public sealed record AllAccounts : AccountSelection;

    public sealed record SingleAccount(AccountId Account) : AccountSelection;

    public sealed record SubsetAccounts(IReadOnlySet<AccountId> Accounts) : AccountSelection;
}

public sealed record SearchScope(SearchMailbox Mailbox = SearchMailbox.AllMail, AccountSelection? Accounts = null)
{
    public AccountSelection Accounts { get; init; } = Accounts ?? AccountSelection.All;
}

public enum SearchResultSource
{
    /// <summary>Found by the local index.</summary>
    Local,

    /// <summary>Found by the server only (already cached, or fetched and stored now).</summary>
    Remote,
}

public sealed record SearchResult(MailThread Thread, SearchResultSource Source);

public enum NarrowKind
{
    Sender,
    Attachment,
    Label,
    Unread,
}

/// <summary>An operator the UI can add to the query ("Narrow it down").</summary>
public sealed record NarrowSuggestion(NarrowKind Kind, string OperatorText, string Title, int MatchCount)
{
    /// <summary>The query text with the operator added.</summary>
    public string AppliedTo(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var baseText = query.Trim();
        return baseText.Length == 0 ? OperatorText : baseText + " " + OperatorText;
    }
}

public sealed record SearchOutcome
{
    public static SearchOutcome Empty { get; } = new();

    /// <summary>What was sent to the server (<c>q</c>), scope included. Empty when nothing was searched.</summary>
    public string RemoteQuery { get; init; } = string.Empty;

    /// <summary>Local results first, then the server's, newest first, one per (account, thread).</summary>
    public ValueList<SearchResult> Results { get; init; } = ValueList<SearchResult>.Empty;

    /// <summary>Positive terms to highlight in subjects.</summary>
    public ValueList<string> HighlightTerms { get; init; } = ValueList<string>.Empty;

    public ValueList<NarrowSuggestion> Suggestions { get; init; } = ValueList<NarrowSuggestion>.Empty;

    /// <summary>False when the local answer ignored or approximated part of the query.</summary>
    public bool IsLocalExact { get; init; } = true;

    /// <summary>Accounts whose server search failed (offline, quota...): the local answer still stands.</summary>
    public IReadOnlyDictionary<AccountId, string> RemoteFailures { get; init; } = new Dictionary<AccountId, string>();

    public IEnumerable<string> ThreadIds => Results.Select(result => result.Thread.Id);
}

/// <summary>A range of UTF-16 code units of a string.</summary>
public readonly record struct TextRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Case- and accent-insensitive highlighting of terms inside a text.</summary>
public static class SearchHighlighter
{
    public static IReadOnlyList<TextRange> Ranges(IEnumerable<string> terms, string text)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(text);
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        var found = new List<TextRange>();
        foreach (var term in terms.Where(term => term.Length > 0))
        {
            var cursor = 0;
            while (cursor < text.Length)
            {
                var index = compare.IndexOf(text.AsSpan(cursor), term, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace, out var length);
                if (index < 0 || length <= 0)
                {
                    break;
                }

                found.Add(new TextRange(cursor + index, length));
                cursor += index + length;
            }
        }

        found.Sort((left, right) => left.Start.CompareTo(right.Start));
        // Merge overlaps.
        var merged = new List<TextRange>();
        foreach (var range in found)
        {
            if (merged.Count > 0 && range.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = new TextRange(last.Start, Math.Max(last.End, range.End) - last.Start);
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }
}
