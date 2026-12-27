using GNative.Core.Mail;
using GNative.Desktop.Mail;
using GNative.Desktop.Services;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Tests;

/// <summary>SW-85: choosing several conversations (Ctrl, Shift, Ctrl+A) and acting on them; Trash and Archive on the open one.</summary>
public class MainWindowSelectionTests
{
    private static (MainWindowViewModel Model, RecordingSource Source) Make()
    {
        var source = new RecordingSource();
        return (new MainWindowViewModel(source, TimeZoneInfo.Utc, FixtureMailSource.TintOf), source);
    }

    private static List<ThreadKey> Keys(MainWindowViewModel model) =>
        [.. model.Entries.Where(entry => entry.IsThread).Select(entry => entry.Key!.Value)];

    [Fact]
    public void CtrlClickBuildsASetAndTheOpenConversationJoinsIt()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.SelectThread(keys[0]);
        model.ToggleChecked(keys[2]);

        Assert.True(model.HasBulkSelection);
        Assert.Equal(2, model.CheckedCount);
        Assert.Equal("2 Conversations Selected", model.BulkTitle);
        Assert.Equal("2 selected", model.BulkCountText);
        Assert.Contains(keys[0], model.CheckedKeys);
        Assert.Contains(keys[2], model.CheckedKeys);
        Assert.False(model.HasSelection);
        Assert.Null(model.Navigation.SelectedThread);
        Assert.True(model.Entries.First(entry => entry.Key == keys[2]).Thread!.IsChecked);
        Assert.False(model.Entries.First(entry => entry.Key == keys[1]).Thread!.IsChecked);
    }

    [Fact]
    public void CtrlClickAgainTakesOneOut_AndOneLeftOpensItAlone()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.SelectThread(keys[0]);
        model.ToggleChecked(keys[1]);
        model.ToggleChecked(keys[2]);
        Assert.Equal(3, model.CheckedCount);

        model.ToggleChecked(keys[1]);
        Assert.Equal(2, model.CheckedCount);
        Assert.False(model.IsChecked(keys[1]));

        model.ToggleChecked(keys[2]);
        Assert.False(model.HasBulkSelection);
        Assert.Equal(0, model.CheckedCount);
        Assert.Equal(keys[0], model.Navigation.SelectedThread);
        Assert.False(model.Entries.First(entry => entry.Key == keys[2]).Thread!.IsChecked);
    }

    [Fact]
    public void ShiftClickSelectsTheRangeInDisplayedOrderSkippingTitles()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.SelectThread(keys[1]);
        model.ExtendCheckedTo(keys[5]);

        Assert.Equal(keys.Skip(1).Take(5).ToHashSet(), model.CheckedKeys.ToHashSet());

        // The anchor stays: a shorter range replaces the longer one, also upwards.
        model.ExtendCheckedTo(keys[0]);
        Assert.Equal(keys.Take(2).ToHashSet(), model.CheckedKeys.ToHashSet());
    }

    [Fact]
    public void CtrlASelectsEveryLoadedRowAndEscapeClears()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.CheckAllLoaded();
        Assert.Equal(keys.Count, model.CheckedCount);
        Assert.Equal($"{keys.Count} Conversations Selected", model.BulkTitle);

        model.ClearChecked();
        Assert.False(model.HasBulkSelection);
        Assert.Equal(0, model.CheckedCount);
        Assert.All(model.Entries.Where(entry => entry.HasViewModel), entry => Assert.False(entry.Thread!.IsChecked));
    }

    [Fact]
    public void SelectModeClickTogglesARowInsteadOfOpeningIt()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.SelectThread(keys[0]);
        model.SetSelectMode(true);
        Assert.True(model.IsSelectMode);
        Assert.Null(model.Navigation.SelectedThread);

        // One chosen row stays chosen and nothing opens; the bar appears with the second.
        model.ToggleChecked(keys[2]);
        Assert.Equal(1, model.CheckedCount);
        Assert.True(model.IsChecked(keys[2]));
        Assert.Null(model.Navigation.SelectedThread);
        Assert.False(model.HasBulkSelection);

        model.ToggleChecked(keys[3]);
        Assert.True(model.HasBulkSelection);
        Assert.Equal("2 selected", model.BulkCountText);

        model.ToggleChecked(keys[3]);
        model.ToggleChecked(keys[2]);
        Assert.Equal(0, model.CheckedCount);
        Assert.Null(model.Navigation.SelectedThread);
        Assert.True(model.IsSelectMode);
    }

    [Fact]
    public void TurningSelectModeOffOrEscapeClearsTheSetAndLeavesTheMode()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.ToggleSelectMode();
        model.ToggleChecked(keys[0]);
        model.ToggleChecked(keys[1]);
        model.ToggleSelectMode();
        Assert.False(model.IsSelectMode);
        Assert.Equal(0, model.CheckedCount);
        Assert.Null(model.Navigation.SelectedThread);

        model.SetSelectMode(true);
        model.CheckAllLoaded();
        model.Escape();
        Assert.False(model.IsSelectMode);
        Assert.Equal(0, model.CheckedCount);
        Assert.All(model.Entries.Where(entry => entry.HasViewModel), entry => Assert.False(entry.Thread!.IsChecked));

        // Outside select mode Escape only forgets a Ctrl/Shift set.
        model.CheckAllLoaded();
        model.Escape();
        Assert.Equal(0, model.CheckedCount);
        Assert.False(model.IsSelectMode);
    }

    [Fact]
    public void SelectAllIsIndeterminateWhenPartialAndTogglesBetweenAllAndNone()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        Assert.False(model.SelectAllState);

        model.SetSelectMode(true);
        model.ToggleChecked(keys[0]);
        model.ToggleChecked(keys[1]);
        Assert.Null(model.SelectAllState);

        model.ToggleSelectAll();
        Assert.True(model.SelectAllState);
        Assert.Equal(keys.Count, model.CheckedCount);

        model.ToggleSelectAll();
        Assert.False(model.SelectAllState);
        Assert.Equal(0, model.CheckedCount);
        Assert.True(model.IsSelectMode);

        model.ToggleChecked(keys[0]);
        model.ToggleChecked(keys[1]);
        Assert.Null(model.SelectAllState);
        model.ToggleSelectAll();
        Assert.True(model.SelectAllState);
    }

    [Fact]
    public void BulkReadAndUnreadAreOfferedByWhatIsChosen()
    {
        var (model, _) = Make();
        var rows = model.Entries.Where(entry => entry.IsThread).Select(entry => entry.Row!).ToList();
        var unread = rows.Where(row => row.IsUnread).Select(row => row.Key).Take(2).ToList();
        var read = rows.Where(row => !row.IsUnread).Select(row => row.Key).Take(2).ToList();
        Assert.Equal(2, unread.Count);
        Assert.Equal(2, read.Count);

        model.SetSelectMode(true);
        Assert.False(model.ShowsMarkRead);
        Assert.False(model.ShowsMarkUnread);

        unread.ForEach(model.ToggleChecked);
        Assert.True(model.ShowsMarkRead);
        Assert.False(model.ShowsMarkUnread);

        model.ClearChecked();
        read.ForEach(model.ToggleChecked);
        Assert.False(model.ShowsMarkRead);
        Assert.True(model.ShowsMarkUnread);

        model.ToggleChecked(unread[0]);
        Assert.True(model.ShowsMarkRead);
        Assert.True(model.ShowsMarkUnread);
    }

    [Fact]
    public void TheReaderPaneTextMatchesTheMac()
    {
        Assert.Equal("Choose what to do with all of them.", MainWindowViewModel.BulkMessage);
        Assert.Equal("Press Esc to clear the selection", MainWindowViewModel.BulkHint);
    }

    [Fact]
    public void ThePlainClickAndJKLeaveTheSetBehind()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.CheckAllLoaded();
        model.SelectThread(keys[3]);
        Assert.Equal(0, model.CheckedCount);
        Assert.Equal(keys[3], model.Navigation.SelectedThread);

        model.CheckAllLoaded();
        model.MoveFocus(1);
        Assert.Equal(0, model.CheckedCount);
        Assert.NotNull(model.Navigation.SelectedThread);
    }

    [Fact]
    public void ARowCreatedAfterTheSelectionAlreadyShowsItsMark()
    {
        var (model, _) = Make();
        model.CheckAllLoaded();
        Assert.All(model.Entries.Where(entry => entry.IsThread), entry => Assert.True(entry.Thread!.IsChecked));
    }

    [Fact]
    public void SelectionIsByStableIdAndSurvivesARefreshThatKeepsTheRows()
    {
        var (model, _) = Make();
        var keys = Keys(model);
        model.ToggleChecked(keys[0]);
        model.ToggleChecked(keys[3]);
        model.Refresh();
        Assert.Equal(2, model.CheckedCount);
        Assert.True(model.IsChecked(keys[3]));
    }

    [Theory]
    [InlineData(ThreadActionKind.Trash)]
    [InlineData(ThreadActionKind.Archive)]
    [InlineData(ThreadActionKind.MarkRead)]
    [InlineData(ThreadActionKind.MarkUnread)]
    public async Task BulkActionsActOnTheWholeSetAndOfferOneUndo(ThreadActionKind kind)
    {
        var (model, source) = Make();
        var keys = Keys(model);
        model.ToggleChecked(keys[0]);
        model.ToggleChecked(keys[2]);
        model.ToggleChecked(keys[4]);
        Assert.True(model.CanAct);

        await model.ActAsync(new ThreadAction(kind));

        var call = Assert.Single(source.Calls);
        Assert.Equal(kind, call.Action.Kind);
        Assert.Equal([keys[0], keys[2], keys[4]], call.Keys.OrderBy(key => keys.IndexOf(key)));
        Assert.Equal("Undo", model.Toast?.ActionText);
        Assert.Equal("3 conversations", model.Toast!.Text);
        await model.UndoAsync();
        Assert.Single(source.Undone);
    }

    [Fact]
    public async Task RemovingTheRowsFromTheListEmptiesTheSet()
    {
        var (model, source) = Make();
        var keys = Keys(model);
        model.ToggleChecked(keys[0]);
        model.ToggleChecked(keys[1]);
        source.Hide(keys[0], keys[1]);
        await Task.Yield();
        model.Refresh();
        Assert.Equal(0, model.CheckedCount);
        Assert.False(model.HasBulkSelection);
    }

    [Fact]
    public async Task TrashingTheOpenConversationOpensTheNextOneLikeArchive()
    {
        foreach (var action in new[] { ThreadAction.Trash, ThreadAction.Archive })
        {
            var (model, source) = Make();
            var keys = Keys(model);
            model.SelectThread(keys[1]);
            await model.ActAsync(action);
            source.Hide(keys[1]);
            model.Refresh();
            Assert.Equal(keys[2], model.Navigation.SelectedThread);
            Assert.Equal(keys[2], model.SelectedThread!.Key);
        }
    }

    [Fact]
    public async Task TrashingTheLastConversationOpensThePreviousOne()
    {
        var (model, source) = Make();
        var keys = Keys(model);
        model.SelectThread(keys[^1]);
        await model.ActAsync(ThreadAction.Trash);
        source.Hide(keys[^1]);
        model.Refresh();
        Assert.Equal(keys[^2], model.Navigation.SelectedThread);
    }

    [Fact]
    public async Task ARowActionDoesNotChangeTheOpenConversation()
    {
        var (model, source) = Make();
        var keys = Keys(model);
        model.SelectThread(keys[0]);
        await model.ActAsync(ThreadAction.Trash, [keys[3]]);
        source.Hide(keys[3]);
        model.Refresh();
        Assert.Equal(keys[0], model.Navigation.SelectedThread);
        Assert.Equal(0, model.CheckedCount);
    }

    private sealed class RecordingSource : ILiveMailSource
    {
        private readonly FixtureMailSource _inner = new();
        private readonly HashSet<ThreadKey> _hidden = [];

        public event EventHandler? Changed;

        public List<(ThreadAction Action, IReadOnlyList<ThreadKey> Keys)> Calls { get; } = [];

        public List<UndoToken> Undone { get; } = [];

        public DateTimeOffset Now => _inner.Now;

        public SyncStatus Footer => SyncStatus.Synced(_inner.Now);

        public void Hide(params ThreadKey[] keys)
        {
            _hidden.UnionWith(keys);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public IReadOnlyList<RailAccount> Accounts() => _inner.Accounts();

        public IReadOnlyList<MailboxItem> Mailboxes() => _inner.Mailboxes();

        public IReadOnlyList<SidebarLabel> Labels(AccountId account) => _inner.Labels(account);

        public IReadOnlyList<ThreadRow> Threads(ThreadQuery query) => [.. _inner.Threads(query).Where(row => !_hidden.Contains(row.Key))];

        public void MarkInboxRead(IReadOnlyList<AccountId> accounts) => _inner.MarkInboxRead(accounts);

        public bool IsLoading(ThreadQuery query) => false;

        public bool HasMore(ThreadQuery query) => false;

        public void LoadMore(ThreadQuery query)
        {
        }

        public void NoteListActivity()
        {
        }

        public void SyncNow()
        {
        }

        public Task<UndoToken?> PerformAsync(ThreadAction action, IReadOnlyList<ThreadKey> keys)
        {
            Calls.Add((action, keys));
            var noun = keys.Count == 1 ? "Conversation" : $"{keys.Count} conversations";
            return Task.FromResult<UndoToken?>(new UndoToken(Guid.NewGuid(), new Dictionary<AccountId, IReadOnlyList<long>>(), [], [], noun));
        }

        public Task<UndoToken?> SetLabelAsync(string labelId, bool applied, IReadOnlyList<ThreadKey> keys) => Task.FromResult<UndoToken?>(null);

        public Task<UndoToken?> MoveAsync(IReadOnlyList<ThreadKey> keys, string labelId) => Task.FromResult<UndoToken?>(null);

        public Task UndoAsync(UndoToken token)
        {
            Undone.Add(token);
            return Task.CompletedTask;
        }
    }
}
