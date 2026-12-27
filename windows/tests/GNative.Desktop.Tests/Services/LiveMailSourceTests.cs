using System.Collections.Concurrent;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Desktop.Mail;
using GNative.Desktop.Navigation;
using GNative.Desktop.Services;
using GNative.Desktop.ViewModels;
using GNative.Desktop.Views;

namespace GNative.Desktop.Tests.Services;

/// <summary>The UI thread of the tests: the source posts here and the test drains it, so nothing touches the view model from two threads.</summary>
internal sealed class UiPump
{
    private readonly ConcurrentQueue<Action> _queue = new();

    public void Post(Action action) => _queue.Enqueue(action);

    public void Drain()
    {
        while (_queue.TryDequeue(out var action))
        {
            action();
        }
    }

    public async Task<bool> UntilAsync(Func<bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            Drain();
            if (condition())
            {
                return true;
            }

            await Task.Delay(20);
        }

        Drain();
        return condition();
    }
}

/// <summary>Ported from LiveMainWindowDataSourceTests, OpenMailboxTests, PageLoadEndToEndTests, ViewListTests and WindowListCoordinatorTests (GNAppCore).</summary>
public class LiveMailSourceTests
{
    private static ThreadQuery Inbox(AccountScope scope, ListFilter filter = ListFilter.All) => new(scope, MailboxSelection.Inbox, filter);

    private static async Task<IReadOnlyList<ThreadRow>> RowsAsync(LiveMailSource source, UiPump pump, ThreadQuery query)
    {
        _ = source.Threads(query);
        Assert.True(await pump.UntilAsync(() => !source.IsLoading(query)));
        return source.Threads(query);
    }

    [Fact]
    public async Task AnUnopenedListAnswersEmptyAndLoadingThenTheRows()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 3);
        Assert.True(await rig.InboxHasAsync(3));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var query = Inbox(AccountScope.All);
        Assert.Empty(source.Threads(query));
        Assert.True(source.IsLoading(query));
        var rows = await RowsAsync(source, pump, query);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal(rig.Id, row.Key.Account));
        Assert.Equal(3, source.Accounts().Single().Unread);
    }

    [Fact]
    public async Task AnAccountListNeverReadsAnotherAccountsRows()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 2);
        var other = new Account("bob@example.test", "Bob Test", 1);
        await rig.Store.SaveAccountAsync(other);
        Assert.True(await rig.InboxHasAsync(2));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var rows = await RowsAsync(source, pump, Inbox(AccountScope.ForAccount(other.Id)));
        Assert.Empty(rows);
    }

    [Fact]
    public async Task ArchiveTakesTheThreadOutOfTheInboxAndUndoPutsItBack()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 2);
        Assert.True(await rig.InboxHasAsync(2));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var query = Inbox(AccountScope.All);
        var rows = await RowsAsync(source, pump, query);
        var target = rows[0].Key;
        var token = await source.PerformAsync(ThreadAction.Archive, [target]);
        Assert.NotNull(token);
        Assert.True(await pump.UntilAsync(() => source.Threads(query).All(row => row.Key != target)));
        await source.UndoAsync(token);
        Assert.True(await pump.UntilAsync(() => source.Threads(query).Any(row => row.Key == target)));
    }

    [Fact]
    public async Task ReadStarAndPinShowOnTheRow()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        Assert.True(await rig.InboxHasAsync(1));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var query = Inbox(AccountScope.All);
        var key = (await RowsAsync(source, pump, query)).Single().Key;
        _ = await source.PerformAsync(ThreadAction.MarkRead, [key]);
        _ = await source.PerformAsync(ThreadAction.Star, [key]);
        _ = await source.PerformAsync(ThreadAction.Pin, [key]);
        Assert.True(await pump.UntilAsync(() => source.Threads(query) is [{ IsUnread: false, IsStarred: true, IsPinned: true }]));
    }

    [Fact]
    public async Task TheUnreadFilterHidesReadThreads()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 2);
        Assert.True(await rig.InboxHasAsync(2));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var all = Inbox(AccountScope.All);
        var key = (await RowsAsync(source, pump, all))[0].Key;
        _ = await source.PerformAsync(ThreadAction.MarkRead, [key]);
        var unread = Inbox(AccountScope.All, ListFilter.Unread);
        _ = source.Threads(unread);
        Assert.True(await pump.UntilAsync(() => !source.IsLoading(unread) && source.Threads(unread).Count == 1 && source.Threads(unread)[0].Key != key));
    }

    [Fact]
    public async Task SearchFindsTheMatchingThreadAndMarksItsMailbox()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 3);
        Assert.True(await rig.InboxHasAsync(3));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var query = Inbox(AccountScope.All) with { Search = "Subject 1" };
        var rows = await RowsAsync(source, pump, query);
        Assert.Contains(rows, row => row.Subject == "Subject 1");
        Assert.All(rows, row => Assert.Equal("Inbox", row.MailboxChip));
    }

    [Fact]
    public async Task ASnapshotIsOnlyHandedToTheUiContext()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        Assert.True(await rig.InboxHasAsync(1));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var raised = 0;
        source.Changed += (_, _) => raised++;
        _ = source.Threads(Inbox(AccountScope.All));
        await Task.Delay(300);
        Assert.Equal(0, raised);
        pump.Drain();
        Assert.True(raised > 0);
    }

    [Fact]
    public async Task LoadMoreReportsWhetherThereIsMoreAndStopsAtTheEnd()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 3);
        Assert.True(await rig.InboxHasAsync(3));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var query = Inbox(AccountScope.All);
        _ = await RowsAsync(source, pump, query);
        Assert.True(source.HasMore(query));
        var more = await source.LoadMoreAsync(query);
        Assert.False(more);
        Assert.False(source.HasMore(query));
    }

    [Fact]
    public async Task MarkAllReadClearsTheInboxUnreadOfThoseAccountsOnly()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 3);
        Assert.True(await rig.InboxHasAsync(3));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        await source.MarkInboxReadAsync([rig.Id]);
        Assert.True(await pump.UntilAsync(() => source.Accounts().Single().Unread == 0));
    }
}

/// <summary>The live behaviour of the window's view model (MainWindowModel+SignIn, +Actions, ListStates).</summary>
public class LiveViewModelTests
{
    private static MainWindowViewModel Make(ServiceRig rig, LiveMailSource source) =>
        new(source, TimeZoneInfo.Utc, _ => new GNative.Desktop.Design.AccountTint("#7C9CFF", "#3355CC"), views: rig.Services.Preferences.Views);

    [Fact]
    public async Task ASignedOutWindowShowsNoAccounts()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var model = Make(rig, source);
        Assert.False(model.NoAccounts);
        await rig.Services.RemoveAccountAsync(rig.Id);
        Assert.True(await pump.UntilAsync(() => model.NoAccounts));
    }

    [Fact]
    public async Task ARemoteAccountAppearsInTheRailWhenItIsAdded()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var model = Make(rig, source);
        Assert.Single(model.Accounts);
        var added = new Account("bob@example.test", "Bob Test", 1);
        await rig.Store.SaveAccountAsync(added);
        await rig.Services.ReorderAsync([rig.Id]);
        Assert.Single(model.Navigation.AccountIds);
    }

    [Fact]
    public async Task ActionsOfferUndoAndUndoRestoresTheThread()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 2);
        Assert.True(await rig.InboxHasAsync(2));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var model = Make(rig, source);
        Assert.True(await pump.UntilAsync(() => model.Entries.Count(entry => entry.IsThread) == 2));
        var key = model.Entries.First(entry => entry.IsThread).Thread!.Row.Key;
        model.SelectThread(key);
        await model.ActAsync(ThreadAction.Archive);
        Assert.Equal("Undo", model.Toast?.ActionText);
        Assert.True(await pump.UntilAsync(() => model.Entries.Count(entry => entry.IsThread) == 1));
        await model.UndoAsync();
        Assert.Null(model.Toast);
        Assert.True(await pump.UntilAsync(() => model.Entries.Count(entry => entry.IsThread) == 2));
    }

    [Fact]
    public async Task SearchWithNothingFoundShowsNoResultsAndLeavingTheMailboxClearsIt()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        Assert.True(await rig.InboxHasAsync(1));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var model = Make(rig, source);
        Assert.True(await pump.UntilAsync(() => model.Entries.Any(entry => entry.IsThread)));
        rig.Gmail.Fault = _ => new GNative.Core.Imap.ImapException(GNative.Core.Imap.ImapErrorKind.Connection);
        model.SetSearch("zzzz-no-such-word");
        Assert.True(await pump.UntilAsync(() => model.ListState == ListViewState.NoResults));
        model.SelectMailbox(MailboxSelection.System(SystemMailbox.Sent));
        Assert.Equal(string.Empty, model.Search);
    }

    [Fact]
    public async Task TheUnreadFilterWithNothingUnreadOffersShowAll()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        Assert.True(await rig.InboxHasAsync(1));
        var pump = new UiPump();
        using var source = await LiveMailSource.CreateAsync(rig.Services, pump.Post);
        var model = Make(rig, source);
        Assert.True(await pump.UntilAsync(() => model.Entries.Any(entry => entry.IsThread)));
        await source.MarkInboxReadAsync([rig.Id]);
        model.SetFilter(ListFilter.Unread);
        Assert.True(await pump.UntilAsync(() => model.ListState == ListViewState.NoUnread));
        Assert.Equal("Show All", model.ListStateAction);
        model.RunListStateAction();
        Assert.Equal(ListFilter.All, model.Filter);
    }

    [Theory]
    [InlineData(SyncStatusKind.Syncing, 3, 10, "Downloading mail\u2026 3 of 10")]
    [InlineData(SyncStatusKind.Syncing, 0, 0, "Syncing\u2026")]
    [InlineData(SyncStatusKind.Waiting, 0, 0, "Waiting for Gmail\u2026")]
    public void TheFooterWordsFollowTheMac(SyncStatusKind kind, int done, int total, string expected) =>
        Assert.Equal(expected, MainWindowViewModel.FooterTextOf(new SyncStatus(kind, null, done, total), DateTimeOffset.UtcNow, TimeZoneInfo.Utc));

    [Fact]
    public void TheFooterSaysHowLongAgoAndWhenOffline()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("Synced just now", MainWindowViewModel.FooterTextOf(SyncStatus.Synced(now.AddSeconds(-5)), now, TimeZoneInfo.Utc));
        Assert.Equal("Synced 7 min ago", MainWindowViewModel.FooterTextOf(SyncStatus.Synced(now.AddMinutes(-7)), now, TimeZoneInfo.Utc));
        Assert.StartsWith("Offline, last synced", MainWindowViewModel.FooterTextOf(SyncStatus.Offline(now.AddHours(-3)), now, TimeZoneInfo.Utc), StringComparison.Ordinal);
        Assert.Equal("Offline", MainWindowViewModel.FooterTextOf(SyncStatus.Offline(null), now, TimeZoneInfo.Utc));
        Assert.Equal("Gmail refused", MainWindowViewModel.FooterTextOf(SyncStatus.Failed("Gmail refused"), now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void ReconcileAddsRemovesAndReordersAccountsWithoutLosingOtherRoutes()
    {
        var a = new AccountId("a");
        var b = new AccountId("b");
        var c = new AccountId("c");
        var state = new NavigationState([a, b]);
        Assert.True(state.SelectScope(AccountScope.ForAccount(b)));
        state.Reconcile([b, a, c]);
        Assert.Equal([b, a, c], state.AccountIds);
        Assert.Equal(AccountScope.ForAccount(b), state.Scope);
        Assert.True(state.SelectScope(AccountScope.ForAccount(c)));
        state.Reconcile([a, b]);
        Assert.Equal(AccountScope.All, state.Scope);
        Assert.Equal([a, b], state.AccountIds);
    }
}
