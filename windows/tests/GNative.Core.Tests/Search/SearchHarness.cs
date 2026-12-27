using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Search;
using GNative.Core.Store;

namespace GNative.Core.Tests.Search;

/// <summary>A fake server side of one account: records requests, answers canned header records, can fail or be slow.</summary>
internal sealed class FakeRemote : IRemoteMessageSearching
{
    private readonly List<string> _queries = [];
    private readonly List<int> _limits = [];

    public IReadOnlyList<MessageHeaderRecord> Results { get; init; } = [];

    public Exception? Failure { get; init; }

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

    public async Task<IReadOnlyList<MessageHeaderRecord>> SearchRemoteAsync(string query, int limit, CancellationToken cancellationToken = default)
    {
        lock (_queries)
        {
            _queries.Add(query);
            _limits.Add(limit);
        }

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        return Failure is not null ? throw Failure : Results;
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
        var clients = new Dictionary<AccountId, IRemoteMessageSearching>();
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

    /// <summary>A server-side message as the header fetch of <c>UID SEARCH X-GM-RAW</c> would map it.</summary>
    public MessageHeaderRecord RemoteMessage(string thread, string subject, string from, double daysAgo = 0.5, string[]? labels = null) => new()
    {
        MessageId = $"m-{thread}",
        ThreadId = thread,
        AllMailUid = 9,
        InternalDate = Date(daysAgo),
        SizeEstimate = 500,
        Subject = subject,
        From = new EmailAddress(from, "Remote Sender"),
        To = new[] { new EmailAddress("alice@example.test") }.ToValueList(),
        LabelIds = (labels ?? [SystemLabel.Inbox]).ToValueList(),
    };

    public void Dispose() => Store.Dispose();
}

internal static class OutcomeExtensions
{
    public static List<string> Ids(this SearchOutcome outcome) => [.. outcome.Results.Select(result => result.Thread.Id)];
}
