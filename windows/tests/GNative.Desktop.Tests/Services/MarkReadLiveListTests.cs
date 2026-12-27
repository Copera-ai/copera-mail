using System.Collections.Specialized;
using GNative.Core.Mail;
using GNative.Desktop.Mail;
using GNative.Desktop.Services;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Tests.Services;

/// <summary>
/// SW-90: opening an unread conversation marks it read, and the window flashed (list and reader empty for a moment). Marking read changes the
/// unread counters, and the live source then refreshes the window many times while the account syncs the change. These tests run the real
/// store, sync and live source under the view model: the open list must never lose a row or its selection, and the sidebar must keep its
/// lines and only change their counts.
/// </summary>
public class MarkReadLiveListTests
{
    [Fact]
    public async Task MarkingTheOpenConversationReadKeepsTheListTheSelectionAndTheSidebarLines()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 4);
        Assert.True(await rig.InboxHasAsync(4));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var window = new MainWindowViewModel(source, TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        Assert.True(await pump.UntilAsync(() => window.Entries.Count(e => e.IsThread) == 4));

        var open = window.Entries.First(entry => entry.IsThread && entry.Row!.IsUnread).Key!.Value;
        window.SelectThread(open);
        var sidebar = window.SidebarItems;
        var inbox = sidebar.Single(item => item is { IsMailbox: true, Title: "Inbox" });
        var unreadBefore = inbox.TintedCounts.Single().Text;
        Assert.Equal("4", unreadBefore);

        var removals = 0;
        var entriesRaised = 0;
        var sidebarReplaced = 0;
        var emptyList = false;
        var selectionLost = false;
        var countRaised = false;
        var railReplaced = 0;
        var refreshes = 0;
        source.Changed += (_, _) => refreshes++;
        ((INotifyCollectionChanged)window.Entries).CollectionChanged += (_, args) =>
        {
            if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset)
            {
                removals++;
            }
        };
        inbox.PropertyChanged += (_, args) => countRaised |= args.PropertyName == nameof(SidebarItemViewModel.TintedCounts);
        window.PropertyChanged += (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(MainWindowViewModel.SidebarItems):
                    sidebarReplaced++;
                    break;
                case nameof(MainWindowViewModel.Entries):
                    entriesRaised++;
                    break;
                case nameof(MainWindowViewModel.Accounts) or nameof(MainWindowViewModel.Views) or nameof(MainWindowViewModel.AllAccounts):
                    railReplaced++;
                    break;
                default:
                    break;
            }

            emptyList |= window.Entries.Count == 0 || window.ListState != ListViewState.Rows;
            selectionLost |= window.Navigation.SelectedThread != open || window.SelectedThread is null;
        };

        await window.ActAsync(ThreadAction.MarkRead, [open]);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        source.SyncNow();
        for (var step = 0; step < 100; step++)
        {
            pump.Drain();
            await Task.Delay(20);
        }

        Assert.Equal("3", inbox.TintedCounts.Single().Text);
        Assert.Equal(0, entriesRaised);
        Assert.Equal(0, railReplaced);
        // At most one snapshot per coalescing window (plus the first and the last), where the same run used to refresh about 35 times in 3 s.
        var allowed = (int)(clock.Elapsed / LiveMailSource.CoalesceDelay) + 2;
        Assert.True(refreshes <= allowed, $"the sync's burst of updates was coalesced ({refreshes} refreshes, at most {allowed})");
        Assert.True(countRaised);
        Assert.Same(sidebar, window.SidebarItems);
        Assert.Equal(0, sidebarReplaced);
        Assert.Equal(0, removals);
        Assert.False(emptyList);
        Assert.False(selectionLost);
        Assert.True(refreshes > 0, "the refresh ran");
        Assert.False(window.Entries.First(entry => entry.Key == open).Row!.IsUnread);
    }

    [Fact]
    public void ASidebarRefreshThatOnlyChangesCountsUpdatesTheLinesInPlace()
    {
        var source = new FixtureMailSource();
        var window = new MainWindowViewModel(source, TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        var sidebar = window.SidebarItems;
        var inbox = sidebar.Single(item => item is { IsMailbox: true, Title: "Inbox" });
        var before = string.Join(' ', inbox.TintedCounts.Select(count => count.Text));
        var raised = new List<string?>();
        inbox.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        var replaced = 0;
        window.PropertyChanged += (_, args) => replaced += args.PropertyName == nameof(MainWindowViewModel.SidebarItems) ? 1 : 0;
        var reads = window.Entries.Where(entry => entry.IsThread && entry.Row!.IsUnread && entry.Row.Key.Account == FixtureMailSource.Nodo).Select(entry => entry.Key!.Value).ToList();
        Assert.NotEmpty(reads);
        foreach (var key in reads)
        {
            source.MarkRead(key);
        }

        window.Refresh();

        Assert.Same(sidebar, window.SidebarItems);
        Assert.Equal(0, replaced);
        Assert.Same(inbox, window.SidebarItems.Single(item => item is { IsMailbox: true, Title: "Inbox" }));
        Assert.NotEqual(before, string.Join(' ', inbox.TintedCounts.Select(count => count.Text)));
        Assert.Contains(nameof(SidebarItemViewModel.TintedCounts), raised);

        // The same refresh again changes nothing: no notification at all.
        raised.Clear();
        window.Refresh();
        Assert.Empty(raised);
        Assert.Equal(0, replaced);
    }

    [Fact]
    public void ARailRefreshThatOnlyChangesCountsUpdatesTheCirclesInPlace()
    {
        var source = new FixtureMailSource();
        var window = new MainWindowViewModel(source, TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        var accounts = window.Accounts;
        var nodo = accounts.Single(item => item.Account.Id == FixtureMailSource.Nodo);
        var all = window.AllAccounts!;
        var unreadBefore = nodo.UnreadText;
        var allBefore = all.UnreadText;
        var raised = new List<string?>();
        nodo.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        var replaced = 0;
        var entriesRaised = 0;
        window.PropertyChanged += (_, args) =>
        {
            replaced += args.PropertyName is nameof(MainWindowViewModel.Accounts) or nameof(MainWindowViewModel.Views) or nameof(MainWindowViewModel.AllAccounts) ? 1 : 0;
            entriesRaised += args.PropertyName == nameof(MainWindowViewModel.Entries) ? 1 : 0;
        };
        foreach (var key in window.Entries.Where(entry => entry.IsThread && entry.Row!.IsUnread && entry.Row.Key.Account == FixtureMailSource.Nodo).Select(entry => entry.Key!.Value).ToList())
        {
            source.MarkRead(key);
        }

        window.Refresh();

        Assert.Same(accounts, window.Accounts);
        Assert.Same(all, window.AllAccounts);
        Assert.Equal(0, replaced);
        Assert.Equal(0, entriesRaised);
        Assert.NotEqual(unreadBefore, nodo.UnreadText);
        Assert.NotEqual(allBefore, all.UnreadText);
        Assert.Contains(nameof(AccountItemViewModel.UnreadText), raised);
        Assert.Contains(nameof(AccountItemViewModel.AutomationName), raised);

        raised.Clear();
        window.Refresh();
        Assert.Empty(raised);
        Assert.Equal(0, replaced);
        Assert.Equal(0, entriesRaised);
    }

    [Fact]
    public void ASidebarRefreshThatChangesALineReplacesTheSidebar()
    {
        var window = new MainWindowViewModel(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        var sidebar = window.SidebarItems;
        window.Navigation.SelectMailbox(MailboxSelection.System(SystemMailbox.Sent));
        Assert.NotSame(sidebar, window.SidebarItems);
        Assert.True(window.SidebarItems.Single(item => item is { IsMailbox: true, Title: "Sent" }).IsSelected);
    }
}
