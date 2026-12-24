using GNative.Core.Mail;
using GNative.Core.Search;

namespace GNative.Core.Gmail.Mapping;

/// <summary>
/// The server half of search for one account over the Gmail client: <c>threads.list?q=</c> for the ids, <c>threads.get</c> in metadata
/// format (a third of the quota of the full format) for a result row. It runs in the interactive quota lane, as a user's search is.
/// </summary>
public sealed class GmailRemoteThreadSearch : IRemoteThreadSearch
{
    private readonly GmailClient _client;
    private readonly AccountId _accountId;

    public GmailRemoteThreadSearch(GmailClient client, AccountId accountId)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _accountId = accountId;
    }

    public async Task<IReadOnlyList<string>> ListThreadIdsAsync(string query, int maxResults, CancellationToken cancellationToken)
    {
        var list = await _client.ListThreadsAsync(new ListParams { Query = query, MaxResults = maxResults }, cancellationToken).ConfigureAwait(false);
        return [.. list.Threads.Select(thread => thread.Id)];
    }

    public async Task<RemoteThread?> GetThreadHeadersAsync(string threadId, IReadOnlyList<string> headers, CancellationToken cancellationToken)
    {
        try
        {
            var thread = await _client.GetThreadAsync(threadId, MessageFormat.Metadata, headers, cancellationToken).ConfigureAwait(false);
            var messages = GmailThreadMapper.Messages(thread, _accountId);
            return messages.Count == 0 ? null : new RemoteThread(GmailThreadMapper.ParseId(thread.HistoryId), messages);
        }
        catch (GmailException)
        {
            return null;
        }
    }
}
