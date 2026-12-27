using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>The exact sidebar numbers: IMAP STATUS after a cycle, optimistic edits and held answers (ported from MailboxCountsTests.swift).</summary>
public sealed class MailboxCountsSyncTests
{
    private static string Hex(ulong id) => FakeGmailServer.Hex(id);

    private static async Task<IReadOnlyDictionary<string, MailboxCount>> CountsAsync(SyncEnv env) => await env.Store.GetMailboxCountsAsync(env.Id);

    [Fact]
    public async Task AFullCycleStoresTheServersNumbersAndSaysSo()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = env.Seed(5);
        _ = env.Gmail.Add("Already read", read: true);
        Assert.True(await env.Sync.SyncNowAsync());

        var counts = await CountsAsync(env);
        Assert.Equal(new MailboxCount(6, 5), counts[SystemLabel.Inbox]);
        Assert.Equal(new MailboxCount(6, 5), counts[MailStore.AllMailCountKey]);
        Assert.Equal(new MailboxCount(0, 0), counts[SystemLabel.Trash]);
        foreach (var key in new[] { SystemLabel.Draft, SystemLabel.Spam, SystemLabel.Sent })
        {
            Assert.True(counts.ContainsKey(key));
        }

        Assert.True(await env.Log.WaitAsync(EventLog.HasKind<SyncEventKind.CountsChanged>));
    }

    [Fact]
    public async Task TheNumbersAreNotCappedByWhatWasDownloaded()
    {
        // The first paint downloads 10 headers; the server says there are 40 in the Inbox.
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { FirstPaintCount = 10 });
        _ = env.Seed(40);
        _ = await env.Sync.SyncNowAsync();
        Assert.Equal(10, (await env.InboxAsync()).Count);
        Assert.Equal(new MailboxCount(40, 40), (await CountsAsync(env))[SystemLabel.Inbox]);
    }

    [Fact]
    public async Task LocalEditsMoveTheNumbersAtOnce()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(5);
        _ = await env.Sync.SyncNowAsync();

        _ = await env.Sync.MarkReadAsync([Hex(ids[0])]);
        Assert.Equal(new MailboxCount(5, 4), (await CountsAsync(env))[SystemLabel.Inbox]);

        _ = await env.Sync.MarkUnreadAsync([Hex(ids[0])]);
        Assert.Equal(new MailboxCount(5, 5), (await CountsAsync(env))[SystemLabel.Inbox]);

        _ = await env.Sync.ArchiveAsync([Hex(ids[1])]);
        var afterArchive = await CountsAsync(env);
        Assert.Equal(new MailboxCount(4, 4), afterArchive[SystemLabel.Inbox]);
        Assert.Equal(new MailboxCount(5, 5), afterArchive[MailStore.AllMailCountKey]);

        _ = await env.Sync.TrashAsync([Hex(ids[2])]);
        var afterTrash = await CountsAsync(env);
        Assert.Equal(new MailboxCount(3, 3), afterTrash[SystemLabel.Inbox]);
        Assert.Equal(new MailboxCount(1, 1), afterTrash[SystemLabel.Trash]);
    }

    [Fact]
    public async Task AnswersAreHeldWhileEditsAreQueuedAndLandAfterTheUpload()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(5);
        _ = await env.Sync.SyncNowAsync();
        _ = await env.Sync.MarkReadAsync([Hex(ids[0])]);

        // The server still shows five unread; the edit has not been uploaded, so its answer must not undo the optimistic four.
        env.Clock.Advance(31);
        _ = await env.Sync.SyncNowAsync();
        Assert.True(env.Gmail.CallCount("STATUS INBOX") >= 2);
        Assert.Equal(new MailboxCount(5, 4), (await CountsAsync(env))[SystemLabel.Inbox]);

        // Once the queue is empty the server's numbers win again.
        env.Clock.Advance(31);
        _ = await env.Sync.SyncNowAsync();
        Assert.Empty(await env.Store.GetPendingOperationsAsync(env.Id));
        Assert.Equal(new MailboxCount(5, 4), (await CountsAsync(env))[SystemLabel.Inbox]);
        env.Gmail.SetFlag(ids[1], "\\Seen", on: true);
        env.Clock.Advance(31);
        _ = await env.Sync.SyncNowAsync();
        Assert.Equal(new MailboxCount(5, 3), (await CountsAsync(env))[SystemLabel.Inbox]);
    }

    [Fact]
    public async Task AQuietCycleAsksAgainOnlyWhenTheNumbersGetOld()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = env.Seed(3);
        _ = await env.Sync.SyncNowAsync();
        var asked = env.Gmail.CallCount("STATUS INBOX");
        Assert.Equal(1, asked);

        _ = await env.Sync.SyncNowAsync(quiet: true, CancellationToken.None);
        Assert.Equal(asked, env.Gmail.CallCount("STATUS INBOX"));

        env.Clock.Advance(31);
        _ = await env.Sync.SyncNowAsync(quiet: true, CancellationToken.None);
        Assert.Equal(asked + 1, env.Gmail.CallCount("STATUS INBOX"));
    }

    [Fact]
    public async Task UserLabelsAreAskedLessOftenThanTheSystemMailboxes()
    {
        await using var env = await SyncEnv.CreateAsync();
        await env.Gmail.CreateMailboxAsync("Receipts", CancellationToken.None);
        _ = env.Gmail.Add("A receipt", labels: ["Receipts"]);
        _ = env.Gmail.Add("Another receipt", labels: ["Receipts"], read: true);
        _ = await env.Sync.SyncNowAsync();
        Assert.Equal(new MailboxCount(2, 1), (await CountsAsync(env))["Receipts"]);
        Assert.Equal(1, env.Gmail.CallCount("STATUS Receipts"));

        env.Clock.Advance(31);
        _ = await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.CallCount("STATUS Receipts"));
        Assert.Equal(2, env.Gmail.CallCount("STATUS INBOX"));

        env.Clock.Advance(100);
        _ = await env.Sync.SyncNowAsync();
        Assert.Equal(2, env.Gmail.CallCount("STATUS Receipts"));
    }

    [Fact]
    public async Task AFailingStatusNeverFailsTheCycleAndStopsAfterThreeFailures()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = env.Seed(2);
        env.Gmail.Fault = call => call.StartsWith("STATUS", StringComparison.Ordinal)
            ? new GNative.Core.Imap.ImapException(GNative.Core.Imap.ImapErrorKind.CommandFailed)
            : null;
        Assert.True(await env.Sync.SyncNowAsync());
        Assert.Equal(3, env.Gmail.CallCount("STATUS"));
        Assert.Empty(await CountsAsync(env));
    }
}
