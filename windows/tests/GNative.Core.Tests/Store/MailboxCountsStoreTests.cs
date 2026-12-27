using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

/// <summary>The stored IMAP STATUS numbers (ported from MailboxCountsStoreTests.swift).</summary>
public sealed class MailboxCountsStoreTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    [Fact]
    public async Task CountsRoundTripPerAccountAndReportChanges()
    {
        using var fixture = new Fixture();
        var counts = new Dictionary<string, MailboxCount> { ["INBOX"] = new(1_284, 312), [MailStore.AllMailCountKey] = new(22_000, 900) };
        Assert.True(await fixture.Store.SetMailboxCountsAsync(fixture.AccountA.Id, counts, Now));
        Assert.Equal(counts, await fixture.Store.GetMailboxCountsAsync(fixture.AccountA.Id));
        Assert.Empty(await fixture.Store.GetMailboxCountsAsync(fixture.AccountB.Id));

        // The same numbers again change nothing; a new number does.
        Assert.False(await fixture.Store.SetMailboxCountsAsync(fixture.AccountA.Id, counts, Now.AddSeconds(30)));
        Assert.True(await fixture.Store.SetMailboxCountsAsync(fixture.AccountA.Id, new Dictionary<string, MailboxCount> { ["INBOX"] = new(1_285, 313) }, Now));
        Assert.Equal(new MailboxCount(1_285, 313), (await fixture.Store.GetMailboxCountsAsync(fixture.AccountA.Id))["INBOX"]);
        Assert.False(await fixture.Store.SetMailboxCountsAsync(fixture.AccountA.Id, new Dictionary<string, MailboxCount>(), Now));
    }

    [Fact]
    public async Task AdjustmentsMoveStoredNumbersNeverBelowZeroAndIgnoreUnknownLabels()
    {
        using var fixture = new Fixture();
        _ = await fixture.Store.SetMailboxCountsAsync(fixture.AccountA.Id, new Dictionary<string, MailboxCount> { ["INBOX"] = new(5, 2), ["TRASH"] = new(0, 0) }, Now);

        var changed = await fixture.Store.AdjustMailboxCountsAsync(
            fixture.AccountA.Id,
            new Dictionary<string, MailboxCount> { ["INBOX"] = new(-1, -1), ["TRASH"] = new(1, 0), ["Label_1"] = new(1, 1) });
        Assert.True(changed);
        var stored = await fixture.Store.GetMailboxCountsAsync(fixture.AccountA.Id);
        Assert.Equal(new MailboxCount(4, 1), stored["INBOX"]);
        Assert.Equal(new MailboxCount(1, 0), stored["TRASH"]);
        Assert.False(stored.ContainsKey("Label_1"));

        _ = await fixture.Store.AdjustMailboxCountsAsync(fixture.AccountA.Id, new Dictionary<string, MailboxCount> { ["INBOX"] = new(-10, -10) });
        Assert.Equal(new MailboxCount(0, 0), (await fixture.Store.GetMailboxCountsAsync(fixture.AccountA.Id))["INBOX"]);
        Assert.False(await fixture.Store.AdjustMailboxCountsAsync(fixture.AccountA.Id, new Dictionary<string, MailboxCount> { ["INBOX"] = new(0, 0) }));
    }

    [Fact]
    public async Task RemovingTheAccountRemovesItsCounts()
    {
        using var fixture = new Fixture();
        _ = await fixture.Store.SetMailboxCountsAsync(fixture.AccountA.Id, new Dictionary<string, MailboxCount> { ["INBOX"] = new(5, 2) }, Now);
        await fixture.Store.RemoveAccountAsync(fixture.AccountA.Id);
        Assert.Empty(await fixture.Store.GetMailboxCountsAsync(fixture.AccountA.Id));
    }

    [Fact]
    public async Task ADatabaseFromBeforeTheCountsTableKeepsItsDataAndGainsTheTable()
    {
        var root = Path.Combine(Path.GetTempPath(), "copera-mail-counts-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "mail.sqlite");
        try
        {
            var account = new Account(new AccountId("legacy"), "legacy@example.test", "Legacy Test");
            using (var old = MailStore.Open(path))
            {
                await old.SaveAccountAsync(account);
                // Back to what the build before this one wrote: no counts table, no migration row.
                await old.WriteAsync(db =>
                {
                    db.Execute("DROP TABLE mailbox_counts");
                    db.Execute("DELETE FROM grdb_migrations WHERE identifier = 'v2-mailbox-counts'");
                });
            }

            using var reopened = MailStore.Open(path);
            Assert.Equal([account.Id], (await reopened.GetAccountsAsync()).Select(item => item.Id));
            Assert.Empty(await reopened.GetMailboxCountsAsync(account.Id));
            Assert.True(await reopened.SetMailboxCountsAsync(account.Id, new Dictionary<string, MailboxCount> { ["INBOX"] = new(3, 1) }, Now));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
