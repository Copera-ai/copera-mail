using System.Globalization;
using System.Text.Json;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Desktop.Mail;
using GNative.Desktop.Navigation;
using GNative.Desktop.Services;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Tests.Services;

/// <summary>Real mailbox counts and the download progress on Windows (SW-95; the Mac side is SW-94).</summary>
public sealed class MailboxCountsTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    private static string? FindVector(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "shared", "vectors", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    [Fact]
    public void SidebarCountsFollowTheSharedVector()
    {
        var path = FindVector("sidebar-count.json");
        Assert.NotNull(path);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var cases = document.RootElement.GetProperty("cases");
        Assert.True(cases.GetArrayLength() >= 10);
        foreach (var item in cases.EnumerateArray())
        {
            var culture = CultureInfo.GetCultureInfo(item.GetProperty("locale").GetString()!.Replace('_', '-'));
            var expected = item.GetProperty("expect").ValueKind == JsonValueKind.Null ? null : item.GetProperty("expect").GetString();
            Assert.Equal(expected, Counts.Sidebar(item.GetProperty("count").GetInt32(), culture));
        }
    }

    [Fact]
    public void TheRailStaysCompactWhileTheSidebarIsExact()
    {
        Assert.Equal("99+", Counts.Capped(1_284));
        Assert.Equal("1,284", Counts.Sidebar(1_284, English));
        Assert.Equal("12,480", Counts.Grouped(12_480, English));
        Assert.Equal("0", Counts.Grouped(-4, English));
    }

    [Fact]
    public void TheDownloadFooterShowsGroupedNumbers()
    {
        var text = MainWindowViewModel.FooterTextOf(SyncStatus.Syncing(4_200, 22_000), DateTimeOffset.UtcNow, TimeZoneInfo.Utc, English);
        Assert.Equal("Downloading mail… 4,200 of 22,000", text);
        Assert.Equal("Syncing…", MainWindowViewModel.FooterTextOf(SyncStatus.Syncing(), DateTimeOffset.UtcNow, TimeZoneInfo.Utc, English));
    }

    [Fact]
    public void TheListSubtitleShowsServerTotalsAndFallsBackToTheLoadedUnread()
    {
        Assert.Equal("12,480 messages · 1,284 unread", MainWindowViewModel.ListSubtitleOf((12_480, 1_284), 7, English));
        Assert.Equal("40 messages", MainWindowViewModel.ListSubtitleOf((40, 0), 7, English));
        Assert.Equal("1 message · 1 unread", MainWindowViewModel.ListSubtitleOf((1, 1), 0, English));
        Assert.Equal("7 unread", MainWindowViewModel.ListSubtitleOf(null, 7, English));
        Assert.Equal(string.Empty, MainWindowViewModel.ListSubtitleOf(null, 0, English));
    }

    [Fact]
    public async Task TheBadgeAndTheRailReadTheStoredInboxUnreadAndFallBackUntilTheServerAnswers()
    {
        // The server answers nothing to STATUS here, so the stored numbers stay empty.
        await using var rig = await ServiceRig.CreateAsync(
            threads: 3, fault: call => call.StartsWith("STATUS", StringComparison.Ordinal) ? new GNative.Core.Imap.ImapException(GNative.Core.Imap.ImapErrorKind.CommandFailed) : null);
        Assert.True(await rig.InboxHasAsync(3));
        Assert.Empty(await rig.Store.GetMailboxCountsAsync(rig.Id));

        // Before any answer: the unread threads downloaded so far.
        Assert.Equal(3, (await rig.Services.UnreadSummaryAsync()).PerAccount[rig.Id]);
        Assert.Equal(3, (await rig.Services.RailAccountsAsync()).Single().Unread);

        _ = await rig.Store.SetMailboxCountsAsync(rig.Id, new Dictionary<string, MailboxCount> { [SystemLabel.Inbox] = new(12_480, 1_284) }, DateTimeOffset.UtcNow);
        var summary = await rig.Services.UnreadSummaryAsync();
        Assert.Equal(1_284, summary.PerAccount[rig.Id]);
        Assert.Equal(1_284, summary.Total);
        Assert.Equal(1_284, (await rig.Services.RailAccountsAsync()).Single().Unread);
    }

    [Fact]
    public async Task TheWindowShowsTheServersTotalsInTheSidebarAndTheListHeader()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 3);
        Assert.True(await rig.InboxHasAsync(3));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        _ = await rig.Store.SetMailboxCountsAsync(
            rig.Id,
            new Dictionary<string, MailboxCount> { [SystemLabel.Inbox] = new(12_480, 1_284), [SystemLabel.Draft] = new(2, 2) },
            DateTimeOffset.UtcNow);
        rig.Services.Hub.Publish([rig.Id]);
        var model = new MainWindowViewModel(source, TimeZoneInfo.Utc, _ => new GNative.Desktop.Design.AccountTint("#7C9CFF", "#3355CC"), views: rig.Services.Preferences.Views);

        Assert.True(await pump.UntilAsync(() => model.SidebarItems.Any(item => item.Mailbox == MailboxSelection.Inbox && item.TintedCounts.Any(count => count.Text == Counts.Sidebar(1_284)))));
        Assert.Equal(Counts.Grouped(12_480) + " messages \u00b7 " + Counts.Grouped(1_284) + " unread", model.ListSubtitle);
        // The rail keeps the compact text.
        Assert.Equal("99+", model.Accounts.Single().UnreadText);
    }

    [Fact]
    public async Task DownloadProgressReachesTheWindowTwiceASecondAtMostAndTheEndAlways()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        var delivered = 0;
        rig.Services.Hub.Delivered += _ => Interlocked.Increment(ref delivered);
        await Task.Delay(300);
        var before = Volatile.Read(ref delivered);

        for (var done = 1; done <= 60; done++)
        {
            await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.Progress(done, 100)));
        }

        await Task.Delay(300);
        var during = Volatile.Read(ref delivered) - before;
        Assert.InRange(during, 1, 2);

        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.Progress(100, 100)));
        Assert.True(await ServiceRig.UntilAsync(() => Task.FromResult(Volatile.Read(ref delivered) - before > during)));
        Assert.NotEqual(SyncStatusKind.Syncing, rig.Services.AggregateStatus().Kind);
    }

    [Fact]
    public async Task ACountsChangeIsPublishedToTheWindow()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        var delivered = 0;
        rig.Services.Hub.Delivered += update =>
        {
            if (update.ChangedAccounts.Contains(rig.Id))
            {
                Interlocked.Increment(ref delivered);
            }
        };
        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.CountsChanged()));
        Assert.True(await ServiceRig.UntilAsync(() => Task.FromResult(Volatile.Read(ref delivered) > 0)));
    }
}
