using System.Globalization;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Desktop.Launch;
using GNative.Desktop.Services;
using GNative.Desktop.Settings;
using GNative.Desktop.Tests.Services;

namespace GNative.Desktop.Tests.Settings;

/// <summary>The Mailbox card's words (ported from AccountMailboxTextTests.swift) and how the card follows the sync.</summary>
public sealed class AccountMailboxTextTests
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    private static AccountMailboxText Words(AccountMailboxSummary summary, CultureInfo? culture = null) => new(summary, Now, culture ?? Us);

    [Fact]
    public void UnknownBeforeTheFirstAnswer()
    {
        var text = Words(new AccountMailboxSummary());
        Assert.Equal("—", text.Messages);
        Assert.Equal("—", text.Inbox);
        Assert.Equal("—", text.Downloaded);
        Assert.Equal("—", text.LastSynced);
        Assert.Null(text.Storage);
    }

    [Fact]
    public void FullNumbersWithGrouping()
    {
        var text = Words(new AccountMailboxSummary { AllMailMessages = 44_904, InboxMessages = 12_480, InboxUnread = 1_284, DownloadedMessages = 44_904 });
        Assert.Equal("44,904 messages", text.Messages);
        Assert.Equal("1,284 unread of 12,480", text.Inbox);
        Assert.Equal("All headers downloaded", text.Downloaded);
    }

    [Fact]
    public void GroupingFollowsTheCulture()
    {
        Assert.Equal("44.904 messages", Words(new AccountMailboxSummary { AllMailMessages = 44_904 }, CultureInfo.GetCultureInfo("pt-BR")).Messages);
    }

    [Fact]
    public void DownloadInFlightShowsProgress()
    {
        var text = Words(new AccountMailboxSummary { AllMailMessages = 44_904, Download = new MailboxDownload(4_200, 44_904) });
        Assert.Equal("Downloading… 4,200 of 44,904", text.Downloaded);
    }

    [Fact]
    public void PartialDownloadWithoutProgressShowsTheGap()
    {
        Assert.Equal("9,000 of 44,904 headers", Words(new AccountMailboxSummary { AllMailMessages = 44_904, DownloadedMessages = 9_000 }).Downloaded);
    }

    [Fact]
    public void LastSyncedIsRelative()
    {
        Assert.Equal("Just now", Words(new AccountMailboxSummary { LastSync = Now.AddSeconds(-20) }).LastSynced);
        Assert.Equal("2 minutes ago", Words(new AccountMailboxSummary { LastSync = Now.AddSeconds(-120) }).LastSynced);
        Assert.Equal("1 hour ago", Words(new AccountMailboxSummary { LastSync = Now.AddMinutes(-70) }).LastSynced);
        Assert.Equal("3 days ago", Words(new AccountMailboxSummary { LastSync = Now.AddDays(-3) }).LastSynced);
    }

    [Fact]
    public void SingleMessageIsSingular()
    {
        Assert.Equal("1 message", Words(new AccountMailboxSummary { AllMailMessages = 1 }).Messages);
    }

    [Fact]
    public void StorageIsPrintedWhenMeasured()
    {
        Assert.Equal("214 MB", Words(new AccountMailboxSummary { StorageBytes = 214_000_000 }).Storage);
    }

    [Fact]
    public async Task TheCardReadsOnceWithStorageThenAgainAfterABurstOfUpdates()
    {
        var admin = new FixtureAccountAdmin { Summary = new AccountMailboxSummary { AllMailMessages = 10, StorageBytes = 5_000 } };
        var account = new AccountId("fixture-personal");
        using var model = new AccountMailboxModel(admin, account, throttle: TimeSpan.FromMilliseconds(20));
        var follow = model.FollowAsync();
        await WaitAsync(() => model.Summary is not null);
        Assert.Equal(5_000, model.Summary!.StorageBytes);

        admin.Summary = new AccountMailboxSummary { AllMailMessages = 11, StorageBytes = null };
        for (var index = 0; index < 5; index++)
        {
            admin.Pulse(account);
        }

        await WaitAsync(() => model.Summary!.AllMailMessages == 11);
        // The storage keeps its first reading; a burst is one reading, not five.
        Assert.Equal(5_000, model.Summary!.StorageBytes);
        await Task.Delay(100);
        lock (admin.SummaryReads)
        {
            Assert.Equal([true, false], admin.SummaryReads);
        }

        model.Dispose();
        await follow;
    }

    [Fact]
    public async Task OtherAccountsDoNotMoveTheCard()
    {
        var admin = new FixtureAccountAdmin();
        using var model = new AccountMailboxModel(admin, new AccountId("fixture-personal"), throttle: TimeSpan.FromMilliseconds(10));
        var follow = model.FollowAsync();
        await WaitAsync(() => model.Summary is not null);
        admin.Pulse(new AccountId("fixture-nodo"));
        await Task.Delay(80);
        lock (admin.SummaryReads)
        {
            Assert.Equal([true], admin.SummaryReads);
        }

        model.Dispose();
        await follow;
    }

    [Fact]
    public void TheLaunchFlagOpensTheAccountPageOverFixtures()
    {
        Assert.True(LaunchOptions.Parse(["--account-settings"]) is { AccountSettings: true, Fixtures: true });
        Assert.False(LaunchOptions.Parse([]).AccountSettings);
    }

    [Fact]
    public async Task TheServiceReadsTheStoredCountsTheDownloadAndTheLastSync()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 3);
        Assert.True(await rig.InboxHasAsync(3));
        _ = await rig.Store.SetMailboxCountsAsync(
            rig.Id,
            new Dictionary<string, MailboxCount> { [SystemLabel.Inbox] = new(12_480, 1_284), [MailStore.AllMailCountKey] = new(44_904, 0) },
            DateTimeOffset.UtcNow);
        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.Progress(4_200, 44_904)));

        var summary = await rig.Services.MailboxSummaryAsync(rig.Id, includeStorage: true);
        Assert.NotNull(summary);
        Assert.Equal(44_904, summary.AllMailMessages);
        Assert.Equal(12_480, summary.InboxMessages);
        Assert.Equal(1_284, summary.InboxUnread);
        Assert.Equal(new MailboxDownload(4_200, 44_904), summary.Download);
        Assert.True(summary.DownloadedMessages >= 3);
        Assert.NotNull(summary.StorageBytes);
        Assert.Null((await rig.Services.MailboxSummaryAsync(rig.Id, includeStorage: false))!.StorageBytes);
        Assert.Null(await rig.Services.MailboxSummaryAsync(new AccountId("nobody"), includeStorage: true));
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
