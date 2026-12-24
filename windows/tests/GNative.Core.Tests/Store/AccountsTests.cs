using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

public sealed class AccountsTests
{
    [Fact]
    public async Task AccountsKeepOrderAndStableId()
    {
        using var fixture = new Fixture();
        var renamed = fixture.AccountA with { Email = "alice.new@example.test" };
        await fixture.Store.SaveAccountAsync(renamed);
        var accounts = await fixture.Store.GetAccountsAsync();
        Assert.Equal([fixture.AccountA.Id, fixture.AccountB.Id], accounts.Select(account => account.Id));
        Assert.Equal("alice.new@example.test", accounts[0].Email);
    }

    [Fact]
    public async Task SyncStateRoundTripsLargeHistoryIds()
    {
        using var fixture = new Fixture();
        var history = (ulong)long.MaxValue + 5;
        await fixture.Store.SetSyncStateAsync(new SyncState(fixture.AccountA.Id, history));
        Assert.Equal(history, (await fixture.Store.GetSyncStateAsync(fixture.AccountA.Id))?.HistoryId);
        Assert.Null(await fixture.Store.GetSyncStateAsync(fixture.AccountB.Id));
    }

    [Fact]
    public async Task LabelsAreReplacedPerAccount()
    {
        using var fixture = new Fixture();
        var inbox = new Label("INBOX", fixture.AccountA.Id, "INBOX", LabelKind.System);
        var work = new Label("Label_1", fixture.AccountA.Id, "Work", colorBackground: "#ffffff", listVisibility: LabelListVisibility.ShowIfUnread);
        await fixture.Store.ReplaceLabelsAsync(fixture.AccountA.Id, [inbox, work]);
        var inboxB = new Label("INBOX", fixture.AccountB.Id, "INBOX", LabelKind.System);
        await fixture.Store.ReplaceLabelsAsync(fixture.AccountB.Id, [inboxB]);
        await fixture.Store.ReplaceLabelsAsync(fixture.AccountA.Id, [work]);
        Assert.Equal([work], await fixture.Store.GetLabelsAsync(fixture.AccountA.Id));
        Assert.Single(await fixture.Store.GetLabelsAsync(fixture.AccountB.Id));
    }

    [Fact]
    public async Task WritesForUnknownAccountsFail()
    {
        using var fixture = new Fixture();
        await Fixture.AssertStoreErrorAsync(
            StoreErrorKind.AccountNotFound, "ghost", () => fixture.Store.SetSyncStateAsync(new SyncState(new AccountId("ghost"), 1)));
    }

    [Fact]
    public async Task FiltersAndMailboxPagesAreCachedPerAccount()
    {
        using var fixture = new Fixture();
        var filter = new MailFilter("f1", fixture.AccountA.Id, "{\"from\":\"x\"}", "{}");
        await fixture.Store.ReplaceFiltersAsync(fixture.AccountA.Id, [filter]);
        Assert.Equal([filter], await fixture.Store.GetFiltersAsync(fixture.AccountA.Id));
        Assert.Empty(await fixture.Store.GetFiltersAsync(fixture.AccountB.Id));
        var page = new MailboxSyncPage(fixture.AccountA.Id, "INBOX", "tok", Fixture.Day(3));
        await fixture.Store.SetMailboxPageAsync(page);
        Assert.Equal(page, await fixture.Store.GetMailboxPageAsync(fixture.AccountA.Id, "INBOX"));
        Assert.Null(await fixture.Store.GetMailboxPageAsync(fixture.AccountB.Id, "INBOX"));
    }

    [Fact]
    public async Task OpensAWalDatabaseOnDisk()
    {
        var (store, root) = MailStore.Temporary();
        try
        {
            var mode = await store.ReadAsync(db => db.Scalar<string>("PRAGMA journal_mode"));
            Assert.Equal("wal", mode);
            await store.SaveAccountAsync(new Account("walt@example.test", "Walt"));
            Assert.Single(await store.GetAccountsAsync());
        }
        finally
        {
            store.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TheSchemaIsTheMacVersionOne()
    {
        using var fixture = new Fixture();
        var tables = await fixture.Store.ReadAsync(
            db => db.Strings("SELECT name FROM sqlite_master WHERE type IN ('table', 'trigger') ORDER BY name"));
        foreach (var expected in new[] { "accounts", "messages", "thread_labels", "blobs", "bodies", "sends", "operations", "messages_fts", "messages_trigram", "contacts", "snoozes", "blobs_to_trash", "grdb_migrations" })
        {
            Assert.Contains(expected, tables);
        }

        Assert.Equal(["v1"], await fixture.Store.ReadAsync(db => db.Strings("SELECT identifier FROM grdb_migrations")));
    }

    [Fact]
    public async Task ReadsOfAnOnDiskStoreRunWhileAWriteIsOpen()
    {
        var (store, root) = MailStore.Temporary();
        try
        {
            await store.SaveAccountAsync(new Account(new AccountId("a"), "a@example.test", "A"));
            using var gate = new ManualResetEventSlim();
            var write = store.WriteAsync(_ => gate.Wait(TimeSpan.FromSeconds(10)));
            var accounts = await store.GetAccountsAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Single(accounts);
            gate.Set();
            await write;
        }
        finally
        {
            store.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }
}
