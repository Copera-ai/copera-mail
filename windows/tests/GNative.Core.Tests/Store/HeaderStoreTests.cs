using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

/// <summary>Header batches and label deltas keyed by All Mail UID (the store side of the IMAP sync; HeaderStoreTests.swift).</summary>
public class HeaderStoreTests
{
    private static MessageHeaderRecord Header(string id, string thread, uint uid, double day, params string[] labels) => Header(id, thread, uid, day, false, labels);

    private static MessageHeaderRecord Header(string id, string thread, uint uid, double day, bool attachments, params string[] labels) => new()
    {
        HasAttachments = attachments,
        MessageId = id,
        ThreadId = thread,
        AllMailUid = uid,
        InternalDate = Fixture.Day(day),
        Subject = "Subject " + id,
        From = new EmailAddress("carol@example.test", "Carol Test"),
        LabelIds = labels.ToValueList(),
    };

    [Fact]
    public async Task ABatchCreatesThreadsAndMessagesAndReportsWhatIsNew()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var summary = await store.UpsertHeadersAsync(fixture.AccountA.Id, [Header("a1", "t1", 1, 1, "INBOX", "UNREAD"), Header("a2", "t1", 2, 2, "INBOX"), Header("b1", "t2", 3, 3, "INBOX", "UNREAD")]);
        Assert.Equal(["a1", "a2", "b1"], summary.InsertedMessageIds.Order(StringComparer.Ordinal));
        Assert.Equal(["t1", "t2"], summary.ThreadIds.Order(StringComparer.Ordinal));
        var threads = (await store.GetThreadsAsync(StoreMailbox.ForLabel(fixture.AccountA.Id, SystemLabel.Inbox), 10)).Threads;
        Assert.Equal(["t2", "t1"], threads.Select(thread => thread.Id));
        Assert.Equal(2, (await store.GetUnreadCountsAsync(fixture.AccountA.Id))["INBOX"]);
        Assert.Equal([1u, 2u, 3u], (await store.GetAllMailUidsAsync(fixture.AccountA.Id)).Order());
    }

    [Fact]
    public async Task AKnownMessageOnlyRefreshesItsUidAndLabels()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        _ = await store.UpsertHeadersAsync(fixture.AccountA.Id, [Header("a1", "t1", 1, 1, "INBOX", "UNREAD")]);
        var again = await store.UpsertHeadersAsync(fixture.AccountA.Id, [Header("a1", "t1", 9, 1, "STARRED")]);
        Assert.Empty(again.InsertedMessageIds);
        Assert.Equal(1, again.UpdatedCount);
        Assert.Equal([9u], await store.GetAllMailUidsAsync(fixture.AccountA.Id));
        Assert.Empty(await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Inbox));
        Assert.Equal(["a1"], await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Starred));
    }

    [Fact]
    public async Task LabelDeltasChangeOnlyTheNamedMessagesAndSkipUnknownUids()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        _ = await store.UpsertHeadersAsync(fixture.AccountA.Id, [Header("a1", "t1", 1, 1, "INBOX", "UNREAD"), Header("a2", "t2", 2, 2, "INBOX", "UNREAD")]);
        var changes = await store.ApplyLabelDeltasAsync(
            fixture.AccountA.Id,
            [new LabelDelta(1, [], ["UNREAD"]), new LabelDelta(2, ["STARRED"], ["INBOX"]), new LabelDelta(99, ["STARRED"], [])]);
        Assert.Equal(["a1", "a2"], changes.Select(change => change.MessageId).Order(StringComparer.Ordinal));
        Assert.Equal(["a1"], await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Inbox));
        Assert.Equal(["a2"], await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Starred));
        Assert.Equal(["a2"], await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Unread));
    }

    [Fact]
    public async Task SettingLabelsMakesTheMessageEqualToTheServer()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        _ = await store.UpsertHeadersAsync(fixture.AccountA.Id, [Header("a1", "t1", 1, 1, "INBOX", "UNREAD", "Work")]);
        _ = await store.SetLabelsAsync(fixture.AccountA.Id, new Dictionary<uint, IReadOnlyList<string>> { [1] = ["STARRED", "Work"] });
        Assert.Empty(await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Inbox));
        Assert.Empty(await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Unread));
        Assert.Equal(["a1"], await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, "Work"));
        Assert.Equal(["a1"], await store.GetMessageIdsByLabelAsync(fixture.AccountA.Id, SystemLabel.Starred));
    }

    [Fact]
    public async Task ExpungedUidsDeleteTheirMessagesAndAThreadThatBecomesEmpty()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        _ = await store.UpsertHeadersAsync(fixture.AccountA.Id, [Header("a1", "t1", 1, 1, "INBOX"), Header("a2", "t1", 2, 2, "INBOX"), Header("b1", "t2", 3, 3, "INBOX")]);
        Assert.Equal(2, await store.DeleteMessagesByUidAsync(fixture.AccountA.Id, [2, 3, 77]));
        Assert.Equal([1u], await store.GetAllMailUidsAsync(fixture.AccountA.Id));
        Assert.Null(await store.GetThreadAsync(fixture.AccountA.Id, "t2"));
        Assert.NotNull(await store.GetThreadAsync(fixture.AccountA.Id, "t1"));
    }

    [Fact]
    public async Task TheSameBatchForAnotherAccountStaysApart()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        _ = await store.UpsertHeadersAsync(fixture.AccountA.Id, [Header("a1", "t1", 1, 1, "INBOX")]);
        _ = await store.UpsertHeadersAsync(fixture.AccountB.Id, [Header("a1", "t1", 1, 1, "INBOX")]);
        _ = await store.DeleteMessagesByUidAsync(fixture.AccountA.Id, [1]);
        Assert.Empty(await store.GetAllMailUidsAsync(fixture.AccountA.Id));
        Assert.Equal([1u], await store.GetAllMailUidsAsync(fixture.AccountB.Id));
    }

    [Fact]
    public async Task TheAttachmentFlagFromTheHeadersShowsOnTheThreadBeforeAnyBody()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var account = fixture.AccountA.Id;
        _ = await store.UpsertHeadersAsync(account, [Header("c1", "t1", 1, 1, true, "INBOX"), Header("c2", "t2", 2, 2, "INBOX")]);
        var list = (await store.GetThreadsAsync(StoreMailbox.ForLabel(account, SystemLabel.Inbox), 10)).Threads;
        Assert.True(list.Single(thread => thread.Id == "t1").HasAttachments);
        Assert.False(list.Single(thread => thread.Id == "t2").HasAttachments);

        // Reading the body makes the answer exact: no real attachment, so the flag goes away.
        await store.SetAttachmentsAsync(account, "c1", []);
        var after = (await store.GetThreadsAsync(StoreMailbox.ForLabel(account, SystemLabel.Inbox), 10)).Threads;
        Assert.False(after.Single(thread => thread.Id == "t1").HasAttachments);
    }

    [Fact]
    public async Task ARefetchNeverClearsTheFlagButCanRaiseIt()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var account = fixture.AccountA.Id;
        _ = await store.UpsertHeadersAsync(account, [Header("c1", "t1", 1, 1, true, "INBOX"), Header("c2", "t2", 2, 2, "INBOX")]);
        _ = await store.UpsertHeadersAsync(account, [Header("c1", "t1", 1, 1, false, "INBOX"), Header("c2", "t2", 2, 2, true, "INBOX")]);
        var list = (await store.GetThreadsAsync(StoreMailbox.ForLabel(account, SystemLabel.Inbox), 10)).Threads;
        Assert.True(list.Single(thread => thread.Id == "t1").HasAttachments);
        Assert.True(list.Single(thread => thread.Id == "t2").HasAttachments);
    }

    [Fact]
    public async Task AliasesKeepTheirOrderAndDropBlanksAndRepeats()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var account = fixture.AccountA.Id;
        await store.SetAliasesAsync(account,
        [
            new EmailAddress("sales@example.test", "Sales"),
            new EmailAddress(" "),
            new EmailAddress("ops@example.test"),
            new EmailAddress("SALES@example.test", "Again"),
        ]);
        var stored = await store.GetAliasesAsync(account);
        Assert.Equal(["sales@example.test", "ops@example.test"], stored.Select(alias => alias.Email));
        Assert.Equal(["Sales", null], stored.Select(alias => alias.Name));
        Assert.Empty(await store.GetAliasesAsync(fixture.AccountB.Id));
        await store.SetAliasesAsync(account, []);
        Assert.Empty(await store.GetAliasesAsync(account));
    }

    [Fact]
    public async Task RemovingTheAccountRemovesItsAliases()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await store.SetAliasesAsync(fixture.AccountA.Id, [new EmailAddress("sales@example.test")]);
        await store.RemoveAccountAsync(fixture.AccountA.Id);
        Assert.Empty(await store.GetAliasesAsync(fixture.AccountA.Id));
    }
}
