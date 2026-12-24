using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Search;
using Xunit;

namespace GNative.Core.Tests.Search;

/// <summary>Ported from the Swift <c>LocalSearchTests</c> (SearchServiceTests.swift).</summary>
public sealed class LocalSearchTests
{
    [Fact]
    public async Task ASetOfAccountsOnlyReturnsItsMembers()
    {
        using var harness = new Harness();
        var third = new Account(new AccountId("acc-c"), "carol@example.test", "Carol Test", 2);
        await harness.Store.SaveAccountAsync(third);
        await harness.PutAsync("in-a", harness.AccountA.Id, subject: "budget a");
        await harness.PutAsync("in-b", harness.AccountB.Id, subject: "budget b");
        await harness.PutAsync("in-c", third.Id, subject: "budget c");
        var both = await harness.SearchAsync("budget", accounts: AccountSelection.Subset([harness.AccountA.Id, third.Id]));
        Assert.Equal(new HashSet<string> { "in-a", "in-c" }, both.Ids().ToHashSet());
        // Unknown ids are ignored; an empty set finds nothing.
        var ghost = await harness.SearchAsync("budget", accounts: AccountSelection.Subset([harness.AccountB.Id, new AccountId("ghost")]));
        Assert.Equal(["in-b"], ghost.Ids());
        Assert.Empty((await harness.SearchAsync("budget", accounts: AccountSelection.Subset([]))).Ids());
        Assert.Equal(
            new HashSet<string> { "in-a", "in-b", "in-c" },
            (await harness.SearchAsync("budget", accounts: AccountSelection.All)).Ids().ToHashSet());
    }

    [Fact]
    public async Task ScopeInboxExcludesArchivedAndAllMailExcludesTrashAndSpam()
    {
        using var harness = new Harness();
        await harness.PutAsync("inbox", daysAgo: 3, subject: "invoice one");
        await harness.PutAsync("archived", daysAgo: 2, labels: [], subject: "invoice two");
        await harness.PutAsync("trashed", daysAgo: 1, labels: ["TRASH"], subject: "invoice three");
        await harness.PutAsync("junk", daysAgo: 1, labels: ["SPAM"], subject: "invoice four");
        Assert.Equal(["inbox"], (await harness.SearchAsync("invoice", SearchMailbox.Inbox)).Ids());
        Assert.Equal(["archived", "inbox"], (await harness.SearchAsync("invoice", SearchMailbox.AllMail)).Ids());
        // An explicit in: wins over the scope.
        Assert.Equal(["trashed"], (await harness.SearchAsync("invoice in:trash", SearchMailbox.Inbox)).Ids());
        Assert.Equal(["junk", "trashed", "archived", "inbox"], (await harness.SearchAsync("invoice in:anywhere")).Ids());
    }

    [Fact]
    public async Task ResultsAreNewestFirst()
    {
        using var harness = new Harness();
        await harness.PutAsync("old", daysAgo: 30, subject: "report");
        await harness.PutAsync("new", daysAgo: 1, subject: "report");
        await harness.PutAsync("mid", daysAgo: 10, subject: "report");
        Assert.Equal(["new", "mid", "old"], (await harness.SearchAsync("report")).Ids());
    }

    [Fact]
    public async Task StructuredOperators()
    {
        using var harness = new Harness();
        await harness.PutAsync("unread", daysAgo: 1, labels: ["INBOX", "UNREAD"], subject: "note a");
        await harness.PutAsync("read", daysAgo: 2, labels: ["INBOX"], subject: "note b");
        await harness.PutAsync("star", daysAgo: 3, labels: ["INBOX", "STARRED"], subject: "note c");
        await harness.PutAsync("att", daysAgo: 4, subject: "note d", attachments: [new Attachment("1", filename: "Budget.xlsx", size: 5)]);
        await harness.PutAsync("big", daysAgo: 5, subject: "note e", size: 5_000_000);
        Assert.Equal(["unread"], (await harness.SearchAsync("note is:unread")).Ids());
        Assert.Equal(["read", "star", "att", "big"], (await harness.SearchAsync("note is:read")).Ids());
        Assert.Equal(["star"], (await harness.SearchAsync("note is:starred")).Ids());
        Assert.Equal(["att"], (await harness.SearchAsync("note has:attachment")).Ids());
        Assert.Equal(["att"], (await harness.SearchAsync("note filename:budget")).Ids());
        Assert.Equal(["big"], (await harness.SearchAsync("note larger:1M")).Ids());
        Assert.Equal(["unread", "read", "star", "att"], (await harness.SearchAsync("note smaller:1M")).Ids());
        Assert.Equal(["unread", "read"], (await harness.SearchAsync("note newer_than:2d")).Ids());
        Assert.Equal(["att", "big"], (await harness.SearchAsync("note older_than:3d")).Ids());
    }

    [Fact]
    public async Task BooleanOperatorsAndGrouping()
    {
        using var harness = new Harness();
        await harness.PutAsync("ab", daysAgo: 1, subject: "alpha beta");
        await harness.PutAsync("ac", daysAgo: 2, subject: "alpha gamma");
        await harness.PutAsync("bc", daysAgo: 3, subject: "beta gamma");
        Assert.Equal(["ab", "ac", "bc"], (await harness.SearchAsync("alpha OR gamma")).Ids());
        Assert.Equal(["ac"], (await harness.SearchAsync("alpha -beta")).Ids());
        Assert.Equal(["ac", "bc"], (await harness.SearchAsync("(alpha OR beta) gamma")).Ids());
        Assert.Equal(["ab"], (await harness.SearchAsync("{alpha beta} -gamma")).Ids());
        Assert.Equal(["ab"], (await harness.SearchAsync("subject:(alpha beta)")).Ids());
        Assert.Equal(["bc"], (await harness.SearchAsync("-alpha")).Ids());
        Assert.Equal(["ab"], (await harness.SearchAsync("\"alpha beta\"")).Ids());
    }

    [Fact]
    public async Task FromToAndMe()
    {
        using var harness = new Harness();
        await harness.PutAsync("c1", daysAgo: 1, subject: "x", from: "carol@example.test");
        await harness.PutAsync("d1", daysAgo: 2, subject: "x", from: "dave@example.test");
        await harness.PutAsync("me1", daysAgo: 3, labels: ["SENT"], subject: "x", from: "alice@example.test");
        Assert.Equal(["c1"], (await harness.SearchAsync("from:carol")).Ids());
        Assert.Equal(["d1"], (await harness.SearchAsync("from:dave@example.test")).Ids());
        Assert.Equal(["me1"], (await harness.SearchAsync("from:me")).Ids());
        var outcome = await harness.SearchAsync("to:alice");
        Assert.True(outcome.Ids().Count == 3 && !outcome.IsLocalExact); // To/Cc/Bcc are approximated
        Assert.True((await harness.SearchAsync("from:carol")).IsLocalExact);
    }

    [Fact]
    public async Task LabelsResolveByNameAndHyphen()
    {
        using var harness = new Harness();
        await harness.Store.ReplaceLabelsAsync(harness.AccountA.Id, [new Label("Label_7", harness.AccountA.Id, "My Projects")]);
        await harness.PutAsync("p", daysAgo: 1, labels: ["INBOX", "Label_7"], subject: "doc");
        await harness.PutAsync("q", daysAgo: 2, labels: ["INBOX"], subject: "doc");
        Assert.Equal(["p"], (await harness.SearchAsync("doc label:my-projects")).Ids());
        Assert.Equal(["p"], (await harness.SearchAsync("doc label:\"My Projects\"")).Ids());
        Assert.Equal(["q"], (await harness.SearchAsync("doc -label:my-projects")).Ids());
    }

    [Fact]
    public async Task AbsoluteDatesAndUnsupportedOperators()
    {
        using var harness = new Harness();
        await harness.PutAsync("recent", daysAgo: 1, subject: "memo");
        await harness.PutAsync("ancient", daysAgo: 4_000, subject: "memo");
        Assert.Equal(["recent"], (await harness.SearchAsync("memo after:2020/01/01")).Ids());
        Assert.Equal(["ancient"], (await harness.SearchAsync("memo before:2020/01/01")).Ids());
        var unsupported = await harness.SearchAsync("memo list:news.example.test");
        Assert.True(unsupported.Ids().SequenceEqual(["recent", "ancient"]) && !unsupported.IsLocalExact);
        Assert.Empty((await harness.SearchAsync(string.Empty)).Results);
    }

    [Fact]
    public async Task CjkQueries()
    {
        using var harness = new Harness();
        await harness.PutAsync("jp", daysAgo: 1, subject: "\u6771\u4EAC\u30BF\u30EF\u30FC\u306E\u898B\u5B66");
        await harness.PutAsync("en", daysAgo: 2, subject: "tokyo tower");
        Assert.Equal(["jp"], (await harness.SearchAsync("\u6771\u4EAC")).Ids());
        Assert.Equal(["jp", "en"], (await harness.SearchAsync("\u30BF\u30EF\u30FC OR tower")).Ids());
    }

    [Fact]
    public async Task UnifiedScopeSearchesEveryAccountAndOneAccountStaysIsolated()
    {
        using var harness = new Harness();
        await harness.PutAsync("a1", daysAgo: 2, subject: "contract");
        await harness.PutAsync("b1", harness.AccountB.Id, daysAgo: 1, subject: "contract");
        var unified = await harness.SearchAsync("contract", accounts: AccountSelection.All);
        Assert.Equal([harness.AccountB.Id, harness.AccountA.Id], unified.Results.Select(result => result.Thread.AccountId).ToList());
        Assert.Equal(["a1"], (await harness.SearchAsync("contract", accounts: AccountSelection.ForAccount(harness.AccountA.Id))).Ids());
        Assert.Equal(["b1"], (await harness.SearchAsync("contract", accounts: AccountSelection.ForAccount(harness.AccountB.Id))).Ids());
    }

    [Fact]
    public async Task FromMeResolvesPerAccountInUnifiedSearch()
    {
        using var harness = new Harness();
        await harness.PutAsync("a1", daysAgo: 2, labels: ["SENT"], subject: "hi", from: "alice@example.test");
        await harness.PutAsync("b1", harness.AccountB.Id, daysAgo: 1, labels: ["SENT"], subject: "hi", from: "bob@example.test");
        await harness.PutAsync("b2", harness.AccountB.Id, daysAgo: 3, subject: "hi", from: "alice@example.test");
        var outcome = await harness.SearchAsync("from:me", accounts: AccountSelection.All);
        Assert.Equal(new HashSet<string> { "a1", "b1" }, outcome.Ids().ToHashSet());
    }
}
