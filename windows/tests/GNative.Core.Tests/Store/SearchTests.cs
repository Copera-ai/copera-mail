using GNative.Core.Mail;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

public sealed class SearchTests
{
    private static async Task IndexAsync(
        Fixture fixture, string id, double day, string subject, string? body = null, AccountId? account = null, string[]? labels = null)
    {
        await fixture.PutAsync(id, day, account, labels, subject);
        if (body is not null)
        {
            await fixture.Store.IndexBodyTextAsync(account ?? fixture.AccountA.Id, id, body);
        }
    }

    private static async Task<List<string>> IdsAsync(Fixture fixture, string text, IReadOnlyList<AccountId>? account = null)
    {
        var hits = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm(text)], account));
        return [.. hits.Select(hit => hit.ThreadId)];
    }

    [Fact]
    public async Task MatchesWholeWordsIgnoringCaseAndAccents()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "m1", 1, "Café da manhã");
        await IndexAsync(fixture, "m2", 2, "Ação urgente");
        Assert.Equal(["t-m1"], await IdsAsync(fixture, "cafe"));
        Assert.Equal(["t-m2"], await IdsAsync(fixture, "ACAO"));
        Assert.Empty(await IdsAsync(fixture, "caf"));
        var prefix = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("caf", isPrefix: true)]));
        Assert.Equal(["t-m1"], prefix.Select(hit => hit.ThreadId));
    }

    [Fact]
    public async Task BodyTextIsSearchableAndSurvivesMetadataUpdates()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "m1", 1, "Plain", "the quarterly zeppelin report");
        Assert.Equal(["t-m1"], await IdsAsync(fixture, "zeppelin"));
        await fixture.PutAsync("m1", 1, labels: ["INBOX", "STARRED"], subject: "Plain");
        Assert.Equal(["t-m1"], await IdsAsync(fixture, "zeppelin"));
    }

    [Fact]
    public async Task AllTermsMustMatchAndNegationsExclude()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "m1", 1, "alpha beta");
        await IndexAsync(fixture, "m2", 2, "alpha gamma");
        var both = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("alpha"), new SearchTerm("beta")]));
        Assert.Equal(["t-m1"], both.Select(hit => hit.ThreadId));
        var without = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("alpha"), new SearchTerm("beta", isNegated: true)]));
        Assert.Equal(["t-m2"], without.Select(hit => hit.ThreadId));
        var onlyNegative = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("beta", isNegated: true)]));
        Assert.Empty(onlyNegative);
    }

    [Fact]
    public async Task UserTextIsNeverFtsSyntax()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "m1", 1, "plain words");
        foreach (var hostile in new[] { "\"", "AND OR NOT", "subject:plain", "plain*", "(", "-", "NEAR(a b)" })
        {
            _ = await IdsAsync(fixture, hostile);
        }

        Assert.Equal(["t-m1"], await IdsAsync(fixture, "plain"));
    }

    [Fact]
    public async Task FieldScopeAndLabelAndAccountFilters()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "m1", 1, "invoice", labels: ["INBOX"]);
        await IndexAsync(fixture, "m2", 2, "invoice", account: fixture.AccountB.Id, labels: ["SENT"]);
        await fixture.Store.IndexBodyTextAsync(fixture.AccountA.Id, "m1", "invoice in body only");
        Assert.Equal(2, (await IdsAsync(fixture, "invoice")).Count);
        Assert.Equal(["t-m2"], await IdsAsync(fixture, "invoice", [fixture.AccountB.Id]));
        var bySender = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("carol", SearchField.Sender)]));
        Assert.Equal(2, bySender.Count);
        var wrongField = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("carol", SearchField.Subject)]));
        Assert.Empty(wrongField);
        var sent = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("invoice")], labelId: "SENT"));
        Assert.Equal(["t-m2"], sent.Select(hit => hit.ThreadId));
    }

    [Fact]
    public async Task ThreadsAreGroupedAndOrderedNewestFirst()
    {
        using var fixture = new Fixture();
        await fixture.Store.UpsertThreadAsync(
            fixture.AccountA.Id,
            "t1",
            [fixture.Message("a", "t1", 1, subject: "meeting notes"), fixture.Message("b", "t1", 2, subject: "meeting notes")]);
        await IndexAsync(fixture, "m3", 5, "meeting notes");
        var hits = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("meeting")]));
        Assert.Equal(2, hits.Count);
        Assert.Equal(["t-m3", "t1"], hits.Select(hit => hit.ThreadId));
    }

    // MARK: CJK

    [Fact]
    public async Task CjkMessagesGoToTheTrigramIndexOnly()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "latin", 1, "hello world");
        await IndexAsync(fixture, "jp", 2, "東京タワーの見学", "来週の予定について");
        Assert.Equal(1, await fixture.Store.GetTrigramIndexedCountAsync());
        Assert.Equal(["t-jp"], await IdsAsync(fixture, "タワー"));
        Assert.Equal(["t-jp"], await IdsAsync(fixture, "予定について"));
        Assert.Empty(await IdsAsync(fixture, "大阪城"));
    }

    [Fact]
    public async Task ShortCjkTermsFallBackToLike()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "jp", 1, "東京へ行く");
        await IndexAsync(fixture, "kr", 2, "서울 방문 계획");
        Assert.Equal(["t-jp"], await IdsAsync(fixture, "東京"));
        Assert.Equal(["t-kr"], await IdsAsync(fixture, "서울"));
        var mixed = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("東京"), new SearchTerm("行く")]));
        Assert.Equal(["t-jp"], mixed.Select(hit => hit.ThreadId));
        var excluded = await fixture.Store.SearchAsync(new SearchQuery([new SearchTerm("方文", isNegated: true), new SearchTerm("東京")]));
        Assert.Equal(["t-jp"], excluded.Select(hit => hit.ThreadId));
    }

    [Fact]
    public async Task DeletingMessagesAndAccountsCleansBothIndexes()
    {
        using var fixture = new Fixture();
        await IndexAsync(fixture, "jp", 1, "東京タワー");
        await IndexAsync(fixture, "b1", 2, "東京タワー", account: fixture.AccountB.Id);
        Assert.Equal(2, await fixture.Store.GetTrigramIndexedCountAsync());
        await fixture.Store.DeleteThreadAsync(fixture.AccountA.Id, "t-jp");
        Assert.Equal(1, await fixture.Store.GetTrigramIndexedCountAsync());
        await fixture.Store.RemoveAccountAsync(fixture.AccountB.Id);
        Assert.Equal(0, await fixture.Store.GetTrigramIndexedCountAsync());
        var leftovers = await fixture.Store.ReadAsync(db => db.Scalar<long>("SELECT COUNT(*) FROM messages_fts"));
        Assert.Equal(0, leftovers);
    }
}
