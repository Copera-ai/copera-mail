using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Search;
using GNative.Core.Store;
using Xunit;

namespace GNative.Core.Tests.Search;

/// <summary>Ported from the Swift <c>RemoteSearchTests</c> (the server side is a fake <see cref="IRemoteThreadSearch"/>).</summary>
public sealed class RemoteSearchTests
{
    [Fact]
    public async Task ServerOnlyThreadsAreHydratedStoredAndMergedNewestFirst()
    {
        // The remote fake needs the harness dates, so build the harness first with a late-bound remote.
        var probe = new Harness();
        var remote = new FakeRemote
        {
            ListIds = ["t-remote", "t-local", "t-cached"],
            Threads = new Dictionary<string, RemoteThread>
            {
                ["t-remote"] = probe.RemoteThreadOf("t-remote", "zeppelin proposal", "sender@example.test", 0.5),
            },
        };
        probe.Dispose();
        using var harness = new Harness(remote);
        await harness.PutAsync("t-local", daysAgo: 5, subject: "zeppelin local");
        await harness.PutAsync("t-cached", daysAgo: 2, subject: "unrelated words"); // cached, but the local index cannot find it

        var outcome = await harness.SearchAsync("zeppelin");
        Assert.Equal(["t-remote", "t-cached", "t-local"], outcome.Ids());
        Assert.Equal(
            [SearchResultSource.Remote, SearchResultSource.Remote, SearchResultSource.Local],
            outcome.Results.Select(result => result.Source).ToList());
        Assert.Empty(outcome.RemoteFailures);

        // Only the thread the cache lacked was fetched, and it is in the store now.
        var fetched = remote.Fetches.Select(fetch => fetch.Id).ToList();
        Assert.Equal(["t-remote"], fetched);
        var stored = await harness.Store.GetThreadAsync(harness.AccountA.Id, "t-remote");
        Assert.NotNull(stored);
        Assert.True(stored.Subject == "zeppelin proposal" && stored.HasAttachments);
        Assert.Equal("sender@example.test", stored.Participants[0].Email);

        // Hydrated by headers only: the fetch names the row headers, and bodies are indexed when the thread is opened.
        Assert.Contains("Subject", remote.Fetches[0].Headers);
        var hits = await harness.Store.SearchAsync(new SearchQuery([new SearchTerm("details")]));
        Assert.Empty(hits);
    }

    [Fact]
    public async Task SameThreadFromBothSourcesAppearsOnce()
    {
        var remote = new FakeRemote { ListIds = ["t1", "t1", "t2"] };
        using var harness = new Harness(remote);
        await harness.PutAsync("t1", daysAgo: 1, subject: "dup word");
        await harness.PutAsync("t2", daysAgo: 2, subject: "dup word");
        var outcome = await harness.SearchAsync("dup");
        Assert.Equal(["t1", "t2"], outcome.Ids());
        Assert.All(outcome.Results, result => Assert.Equal(SearchResultSource.Local, result.Source));
        Assert.Empty(remote.Fetches);
    }

    [Fact]
    public async Task RemoteQueryCarriesTheScope()
    {
        var remote = new FakeRemote();
        using var harness = new Harness(remote);
        _ = await harness.SearchAsync("from:ana {a b}", SearchMailbox.Inbox);
        _ = await harness.SearchAsync("in:sent invoice", SearchMailbox.Inbox);
        _ = await harness.SearchAsync("invoice", SearchMailbox.AllMail);
        Assert.Equal(["from:ana (a OR b) in:inbox", "in:sent invoice", "invoice"], remote.Queries);
        Assert.Equal(25, remote.Limits[0]);
    }

    [Fact]
    public async Task ServerFailureKeepsTheLocalAnswer()
    {
        var remote = new FakeRemote { ListFailure = new InvalidOperationException("denied") };
        using var harness = new Harness(remote);
        await harness.PutAsync("t1", daysAgo: 1, subject: "survivor");
        var outcome = await harness.SearchAsync("survivor");
        Assert.Equal(["t1"], outcome.Ids());
        Assert.True(outcome.RemoteFailures.ContainsKey(harness.AccountA.Id));
    }

    [Fact]
    public async Task UnifiedSearchAsksEachAccountAndSkipsAccountsWithoutClient()
    {
        using var probe = new Harness();
        var remoteB = new FakeRemote
        {
            ListIds = ["b-remote"],
            Threads = new Dictionary<string, RemoteThread> { ["b-remote"] = RemoteForB(probe) },
        };
        var remoteA = new FakeRemote { ListIds = ["a-remote"] }; // a-remote cannot be fetched: it is dropped, the rest stands
        using var harness = new Harness(remoteA, remoteB);
        await harness.PutAsync("a1", daysAgo: 3, subject: "shared topic");
        var outcome = await harness.SearchAsync("shared", accounts: AccountSelection.All);
        Assert.Equal(["b-remote", "a1"], outcome.Ids());
        Assert.Equal([harness.AccountB.Id, harness.AccountA.Id], outcome.Results.Select(result => result.Thread.AccountId).ToList());
        Assert.True(remoteA.WasAsked);
        Assert.True(remoteB.WasAsked);
    }

    private static RemoteThread RemoteForB(Harness harness)
    {
        var message = new Message(
            "m-b-remote",
            harness.AccountB.Id,
            "b-remote",
            harness.Date(0.2),
            snippet: "s",
            subject: "shared topic",
            from: new EmailAddress("x@example.test"),
            labelIds: [SystemLabel.Inbox]);
        return new RemoteThread(9, [message]);
    }

    [Fact]
    public async Task AccountScopeNeverAsksTheOtherAccount()
    {
        var remoteA = new FakeRemote();
        var remoteB = new FakeRemote();
        using var harness = new Harness(remoteA, remoteB);
        _ = await harness.SearchAsync("anything", accounts: AccountSelection.ForAccount(harness.AccountA.Id));
        Assert.True(remoteA.WasAsked);
        Assert.False(remoteB.WasAsked);
    }

    [Fact]
    public async Task EmptyQueryAsksNobody()
    {
        var remote = new FakeRemote { ListIds = ["x"] };
        using var harness = new Harness(remote);
        var outcome = await harness.SearchAsync("   ");
        Assert.True(outcome.Results.Count == 0 && !remote.WasAsked);
    }

    [Fact]
    public async Task LocalAnswerIsDeliveredBeforeTheServerAnswers()
    {
        var remote = new FakeRemote { Delay = TimeSpan.FromMilliseconds(100) };
        using var harness = new Harness(remote);
        await harness.PutAsync("t1", daysAgo: 1, subject: "early bird");
        List<string>? partial = null;
        var askedWhenPartialArrived = true;
        var outcome = await harness.Service.SearchAsync(
            "early",
            new SearchScope(SearchMailbox.AllMail, AccountSelection.ForAccount(harness.AccountA.Id)),
            onLocal: local =>
            {
                partial = local.Ids();
                askedWhenPartialArrived = remote.WasAsked;
                return Task.CompletedTask;
            });
        Assert.Equal(["t1"], partial);
        Assert.False(askedWhenPartialArrived);
        Assert.Equal(["t1"], outcome.Ids());
    }

    [Fact]
    public async Task CancellationStopsTheSearchAndTheServerCalls()
    {
        var remote = new FakeRemote { Delay = TimeSpan.FromSeconds(30) };
        using var harness = new Harness(remote);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.Service.SearchAsync(
            "anything",
            new SearchScope(SearchMailbox.AllMail, AccountSelection.ForAccount(harness.AccountA.Id)),
            cancellationToken: cancel.Token));
    }
}
