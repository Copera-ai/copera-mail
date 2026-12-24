using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Search;
using GNative.Core.Store;

namespace GNative.Core.Tests.Search;

/// <summary>A fake server side of one account: records requests, answers canned ids and threads, can fail or be slow.</summary>
internal sealed class FakeRemote : IRemoteThreadSearch
{
    private readonly List<string> _queries = [];
    private readonly List<(string Id, IReadOnlyList<string> Headers)> _fetches = [];
    private readonly List<int> _limits = [];

    public IReadOnlyList<string> ListIds { get; init; } = [];

    public IReadOnlyDictionary<string, RemoteThread> Threads { get; init; } = new Dictionary<string, RemoteThread>();

    public Exception? ListFailure { get; init; }

    public TimeSpan Delay { get; init; }

    public IReadOnlyList<string> Queries
    {
        get
        {
            lock (_queries)
            {
                return [.. _queries];
            }
        }
    }

    public IReadOnlyList<(string Id, IReadOnlyList<string> Headers)> Fetches
    {
        get
        {
            lock (_queries)
            {
                return [.. _fetches];
            }
        }
    }

    public IReadOnlyList<int> Limits
    {
        get
        {
            lock (_queries)
            {
                return [.. _limits];
            }
        }
    }

    public bool WasAsked => Queries.Count > 0;

    public async Task<IReadOnlyList<string>> ListThreadIdsAsync(string query, int maxResults, CancellationToken cancellationToken)
    {
        lock (_queries)
        {
            _queries.Add(query);
            _limits.Add(maxResults);
        }

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        return ListFailure is not null ? throw ListFailure : ListIds;
    }

    public Task<RemoteThread?> GetThreadHeadersAsync(string threadId, IReadOnlyList<string> headers, CancellationToken cancellationToken)
    {
        lock (_queries)
        {
            _fetches.Add((threadId, headers));
        }

        return Task.FromResult(Threads.TryGetValue(threadId, out var thread) ? thread : null);
    }
}

/// <summary>Two fictitious accounts, a throwaway store and one fake server per account (the Swift <c>Harness</c>).</summary>
internal sealed class Harness : IDisposable
{
    public Harness(FakeRemote? remoteA = null, FakeRemote? remoteB = null)
    {
        Store = MailStore.InMemory();
        Store.SaveAccountAsync(AccountA).GetAwaiter().GetResult();
        Store.SaveAccountAsync(AccountB).GetAwaiter().GetResult();
        var clients = new Dictionary<AccountId, IRemoteThreadSearch>();
        if (remoteA is not null)
        {
            clients[AccountA.Id] = remoteA;
        }

        if (remoteB is not null)
        {
            clients[AccountB.Id] = remoteB;
        }

        RemoteA = remoteA;
        RemoteB = remoteB;
        var reference = Now;
        Service = new SearchService(Store, clients, now: () => reference, timeZone: TimeZoneInfo.Utc);
    }

    public MailStore Store { get; }

    public Account AccountA { get; } = new(new AccountId("acc-a"), "alice@example.test", "Alice Test", 0);

    public Account AccountB { get; } = new(new AccountId("acc-b"), "bob@example.test", "Bob Test", 1);

    public FakeRemote? RemoteA { get; }

    public FakeRemote? RemoteB { get; }

    public SearchService Service { get; }

    public DateTimeOffset Now { get; } = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    public DateTimeOffset Date(double daysAgo) => Now.AddSeconds(-daysAgo * 86_400);

    public async Task<string> PutAsync(
        string id,
        AccountId? account = null,
        double daysAgo = 1,
        string[]? labels = null,
        string subject = "Hello",
        string from = "carol@example.test",
        int size = 1_000,
        IReadOnlyList<Attachment>? attachments = null)
    {
        var owner = account ?? AccountA.Id;
        var name = char.ToUpperInvariant(from[0]) + from[1..from.IndexOf('@', StringComparison.Ordinal)] + " Test";
        var message = new Message(
            $"m-{id}",
            owner,
            id,
            Date(daysAgo),
            sizeEstimate: size,
            snippet: "snippet",
            subject: subject,
            from: new EmailAddress(from, name),
            to: [new EmailAddress("alice@example.test")],
            labelIds: (labels ?? [SystemLabel.Inbox]).ToValueList(),
            attachments: attachments?.ToValueList());
        await Store.UpsertThreadAsync(owner, id, [message]);
        return id;
    }

    public Task<SearchOutcome> SearchAsync(string text, SearchMailbox mailbox = SearchMailbox.AllMail, AccountSelection? accounts = null) =>
        Service.SearchAsync(text, new SearchScope(mailbox, accounts ?? AccountSelection.ForAccount(AccountA.Id)));

    /// <summary>A server-side thread as <c>threads.get</c> in metadata format would map to the domain model.</summary>
    public RemoteThread RemoteThreadOf(string id, string subject, string from, double daysAgo = 0.5, string[]? labels = null)
    {
        var message = new Message(
            $"m-{id}",
            AccountA.Id,
            id,
            Date(daysAgo),
            sizeEstimate: 500,
            snippet: "s",
            subject: subject,
            from: new EmailAddress(from, "Remote Sender"),
            to: [new EmailAddress("alice@example.test")],
            labelIds: (labels ?? [SystemLabel.Inbox]).ToValueList(),
            attachments: [new Attachment("1", "att-1", "report.pdf", "application/pdf", 10)]);
        return new RemoteThread(9, [message]);
    }

    public void Dispose() => Store.Dispose();
}

internal static class OutcomeExtensions
{
    public static List<string> Ids(this SearchOutcome outcome) => [.. outcome.Results.Select(result => result.Thread.Id)];
}
