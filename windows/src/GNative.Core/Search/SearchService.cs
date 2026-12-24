using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Search;

/// <summary>A thread fetched from the server for a result row: its history id and the messages mapped to the domain model.</summary>
public sealed record RemoteThread(ulong? HistoryId, IReadOnlyList<Message> Messages);

/// <summary>
/// The server half of a search for one account (Gmail <c>threads.list?q=</c> and <c>threads.get</c> in metadata format). The Gmail
/// client's adapter implements it; tests use a fake. No network lives in this assembly's search layer.
/// </summary>
public interface IRemoteThreadSearch
{
    /// <summary>The ids of the threads matching the Gmail query <paramref name="query"/>, up to <paramref name="maxResults"/>.</summary>
    Task<IReadOnlyList<string>> ListThreadIdsAsync(string query, int maxResults, CancellationToken cancellationToken);

    /// <summary>
    /// One thread with only the given header names, snippet and labels (<c>format=metadata</c>: a result row needs nothing more,
    /// and it costs a third of the full format). Null when the thread cannot be read.
    /// </summary>
    Task<RemoteThread?> GetThreadHeadersAsync(string threadId, IReadOnlyList<string> headers, CancellationToken cancellationToken);
}

/// <summary>
/// Runs a search: parses the Gmail syntax, answers from the local index at once, asks Gmail for every account in scope, hydrates the
/// server-only threads into the store and merges everything.
/// </summary>
public sealed class SearchService
{
    /// <summary>The headers a result row shows.</summary>
    public static IReadOnlyList<string> RowHeaders { get; } =
    [
        "From", "To", "Cc", "Bcc", "Reply-To", "Subject", "Date", "Message-ID", "In-Reply-To", "References", "List-Id", "Content-Type",
    ];

    private readonly MailStore _store;
    private readonly IReadOnlyDictionary<AccountId, IRemoteThreadSearch> _clients;
    private readonly int _remoteLimit;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo _timeZone;

    /// <param name="store">The local store.</param>
    /// <param name="clients">The server side of each account. An account without one is searched locally only.</param>
    /// <param name="remoteLimit">Threads asked from the server per account.</param>
    /// <param name="now">The clock (relative dates).</param>
    /// <param name="timeZone">The zone absolute and relative dates are read in (the local one by default).</param>
    public SearchService(
        MailStore store,
        IReadOnlyDictionary<AccountId, IRemoteThreadSearch> clients,
        int remoteLimit = 25,
        Func<DateTimeOffset>? now = null,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clients);
        _store = store;
        _clients = clients;
        _remoteLimit = remoteLimit;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    /// <param name="text">What the user typed.</param>
    /// <param name="scope">Mailbox and accounts.</param>
    /// <param name="limit">Most results returned.</param>
    /// <param name="onLocal">Called with the local answer before the server is asked, so the UI can show it right away.</param>
    /// <param name="cancellationToken">Cancels the server calls too.</param>
    public async Task<SearchOutcome> SearchAsync(
        string text,
        SearchScope scope,
        int limit = 100,
        Func<SearchOutcome, Task>? onLocal = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(scope);
        var query = QueryParser.Parse(text);
        if (query.IsEmpty)
        {
            return SearchOutcome.Empty;
        }

        var accounts = await AccountIdsAsync(scope.Accounts, cancellationToken).ConfigureAwait(false);
        var remoteQuery = RemoteQuery(query, scope.Mailbox);
        var highlights = query.Expression.HighlightTerms;

        // 1. Local, per account (each has its own address for from:me).
        var localHits = new List<SearchHit>();
        var isExact = true;
        foreach (var account in accounts)
        {
            var answer = await LocalHitsAsync(query, account, scope.Mailbox, limit, cancellationToken).ConfigureAwait(false);
            localHits.AddRange(answer.Hits);
            isExact = isExact && answer.IsExact;
        }

        var localKeys = localHits.Select(hit => (hit.AccountId, hit.ThreadId)).ToHashSet();
        var localResults = await ResultsAsync(localHits, SearchResultSource.Local, cancellationToken).ConfigureAwait(false);
        var context = new OutcomeContext(query, remoteQuery, highlights, isExact, limit);
        if (onLocal is not null)
        {
            var partial = await OutcomeAsync(context, localResults, new Dictionary<AccountId, string>(), cancellationToken).ConfigureAwait(false);
            await onLocal(partial).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Server, then hydrate what the cache does not have.
        var (remoteHits, failures) = await RemoteHitsAsync(remoteQuery, accounts, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var fresh = remoteHits.Where(hit => !localKeys.Contains((hit.AccountId, hit.ThreadId))).ToList();
        var hydrated = await HydrateAsync(fresh, cancellationToken).ConfigureAwait(false);
        var remoteResults = await ResultsAsync(hydrated, SearchResultSource.Remote, cancellationToken).ConfigureAwait(false);

        // 3. Merge: one per (account, thread), local first, newest first (stable).
        var seen = new HashSet<(AccountId, string)>();
        var merged = localResults.Concat(remoteResults).Where(result => seen.Add((result.Thread.AccountId, result.Thread.Id))).ToList();
        return await OutcomeAsync(context, merged, failures, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The server <c>q</c>: the canonical query plus the scope, unless the query names a folder itself.</summary>
    internal static string RemoteQuery(Query query, SearchMailbox mailbox)
    {
        var baseText = query.GmailString;
        if (mailbox != SearchMailbox.Inbox || query.Expression.HasFolderTerm)
        {
            return baseText;
        }

        return baseText.Length == 0 ? "in:inbox" : baseText + " in:inbox";
    }

    private async Task<IReadOnlyList<AccountId>> AccountIdsAsync(AccountSelection selection, CancellationToken cancellationToken)
    {
        switch (selection)
        {
            case AccountSelection.SingleAccount single:
                return [single.Account];
            case AccountSelection.SubsetAccounts subset:
                return [.. (await _store.GetAccountsAsync(cancellationToken).ConfigureAwait(false)).Select(account => account.Id).Where(subset.Accounts.Contains)];
            default:
                return [.. (await _store.GetAccountsAsync(cancellationToken).ConfigureAwait(false)).Select(account => account.Id)];
        }
    }

    private sealed record LocalAnswer(IReadOnlyList<SearchHit> Hits, bool IsExact);

    private async Task<LocalAnswer> LocalHitsAsync(
        Query query, AccountId account, SearchMailbox mailbox, int limit, CancellationToken cancellationToken)
    {
        var labels = await _store.GetLabelsAsync(account, cancellationToken).ConfigureAwait(false);
        var me = (await _store.GetAccountAsync(account, cancellationToken).ConfigureAwait(false))?.Email;
        var translation = LocalTranslator.Translate(query, new TranslationContext(me, labels, _now(), _timeZone));
        var parts = new List<SearchExpression> { translation.Expression };
        if (!query.Expression.HasFolderTerm)
        {
            if (mailbox == SearchMailbox.Inbox)
            {
                parts.Add(SearchExpression.OfCondition(SearchCondition.ForLabel(SystemLabel.Inbox)));
            }
            else
            {
                parts.Add(SearchExpression.Not(SearchExpression.OfCondition(SearchCondition.ForLabel(SystemLabel.Trash))));
                parts.Add(SearchExpression.Not(SearchExpression.OfCondition(SearchCondition.ForLabel(SystemLabel.Spam))));
            }
        }

        var hits = await _store.SearchAsync(new SearchRequest(SearchExpression.And(parts), [account], limit), cancellationToken).ConfigureAwait(false);
        return new LocalAnswer(hits, translation.IsExact);
    }

    /// <summary>Asks every account's server at once. A failure only marks that account (the local answer stands).</summary>
    private async Task<(List<SearchHit> Hits, Dictionary<AccountId, string> Failures)> RemoteHitsAsync(
        string remoteQuery, IReadOnlyList<AccountId> accounts, CancellationToken cancellationToken)
    {
        var targets = accounts.Where(_clients.ContainsKey).ToList();
        var answers = await Task.WhenAll(targets.Select(async id =>
        {
            try
            {
                var ids = await _clients[id].ListThreadIdsAsync(remoteQuery, _remoteLimit, cancellationToken).ConfigureAwait(false);
                return (Id: id, Ids: ids, Error: (string?)null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return (Id: id, Ids: (IReadOnlyList<string>)[], Error: null);
            }
#pragma warning disable CA1031 // Any server failure only marks this account: the local answer stands.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                return (Id: id, Ids: (IReadOnlyList<string>)[], Error: exception.Message);
            }
        })).ConfigureAwait(false);

        var failures = new Dictionary<AccountId, string>();
        var byAccount = new Dictionary<AccountId, IReadOnlyList<string>>();
        foreach (var (id, ids, error) in answers)
        {
            if (error is not null)
            {
                failures[id] = error;
            }
            else
            {
                byAccount[id] = ids;
            }
        }

        var hits = new List<SearchHit>();
        foreach (var id in accounts)
        {
            if (byAccount.TryGetValue(id, out var ids))
            {
                hits.AddRange(ids.Select(threadId => new SearchHit(id, threadId, DateTimeOffset.MinValue)));
            }
        }

        return (hits, failures);
    }

    /// <summary>Fetches and stores the threads the cache lacks; returns the ones that are in the store afterwards.</summary>
    private async Task<List<SearchHit>> HydrateAsync(List<SearchHit> hits, CancellationToken cancellationToken)
    {
        var ready = new HashSet<(AccountId, string)>();
        var missing = new List<SearchHit>();
        foreach (var hit in hits)
        {
            if (await _store.GetThreadAsync(hit.AccountId, hit.ThreadId, cancellationToken).ConfigureAwait(false) is not null)
            {
                ready.Add((hit.AccountId, hit.ThreadId));
            }
            else
            {
                missing.Add(hit);
            }
        }

        var fetched = await Task.WhenAll(missing.Where(hit => _clients.ContainsKey(hit.AccountId)).Select(async hit =>
        {
            try
            {
                // Headers, snippet and labels are all a result row shows; the bodies come when the thread is opened.
                var thread = await _clients[hit.AccountId].GetThreadHeadersAsync(hit.ThreadId, RowHeaders, cancellationToken).ConfigureAwait(false);
                if (thread is null || thread.Messages.Count == 0)
                {
                    return ((AccountId, string)?)null;
                }

                await _store.UpsertThreadAsync(hit.AccountId, hit.ThreadId, thread.Messages, thread.HistoryId, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                return (hit.AccountId, hit.ThreadId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
#pragma warning disable CA1031 // A thread that cannot be fetched or stored is simply left out of the results.
            catch (Exception)
#pragma warning restore CA1031
            {
                return null;
            }
        })).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var key in fetched.OfType<(AccountId, string)>())
        {
            ready.Add(key);
        }

        return [.. hits.Where(hit => ready.Contains((hit.AccountId, hit.ThreadId)))];
    }

    private async Task<List<SearchResult>> ResultsAsync(
        IEnumerable<SearchHit> hits, SearchResultSource source, CancellationToken cancellationToken)
    {
        var output = new List<SearchResult>();
        foreach (var hit in hits)
        {
            if (await _store.GetThreadAsync(hit.AccountId, hit.ThreadId, cancellationToken).ConfigureAwait(false) is { } thread)
            {
                output.Add(new SearchResult(thread, source));
            }
        }

        return output;
    }

    private sealed record OutcomeContext(Query Query, string RemoteQuery, IReadOnlyList<string> Highlights, bool IsLocalExact, int Limit);

    private async Task<SearchOutcome> OutcomeAsync(
        OutcomeContext context,
        List<SearchResult> results,
        Dictionary<AccountId, string> failures,
        CancellationToken cancellationToken)
    {
        // OrderByDescending is stable: equal dates keep local before remote.
        var cut = results.OrderByDescending(result => result.Thread.LastDate).Take(context.Limit).ToList();
        var names = new Dictionary<AccountId, Dictionary<string, string>>();
        foreach (var account in cut.Select(result => result.Thread.AccountId).Distinct())
        {
            var user = (await _store.GetLabelsAsync(account, cancellationToken).ConfigureAwait(false)).Where(label => label.Kind == LabelKind.User);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var label in user)
            {
                map.TryAdd(label.Id, label.Name);
            }

            names[account] = map;
        }

        return new SearchOutcome
        {
            RemoteQuery = context.RemoteQuery,
            Results = cut.ToValueList(),
            HighlightTerms = context.Highlights.ToValueList(),
            Suggestions = NarrowIt.Suggestions(context.Query, [.. cut.Select(result => result.Thread)], names).ToValueList(),
            IsLocalExact = context.IsLocalExact,
            RemoteFailures = failures,
        };
    }
}
