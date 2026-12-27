using GNative.Core.Mail;
using GNative.Desktop.Mail;
using GNative.Desktop.Reader;
using GNative.Desktop.Services;
using GNative.Desktop.ViewModels;
using static GNative.Desktop.Tests.Reader.ReaderFixtures;

namespace GNative.Desktop.Tests.Reader;

/// <summary>
/// SW-84 bug A: opening an unread conversation marked it read, the list published a new row for it, and that cancelled the load that
/// was running, so the reader stayed on "Loading conversation…". The fake store below publishes a change when it marks a thread read.
/// </summary>
public class OpenUnreadConversationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnreadConversationLoadsOnTheFirstClickAndIsMarkedReadOnce(bool throughTheOpener)
    {
        var store = new MarkingStore();
        var window = new MainWindowViewModel(store, TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        var unread = window.Entries.Select(entry => entry.Row).First(row => row is { IsUnread: true })!.Key;
        var provider = new GatedProvider(Content(Message("m1")));
        var reader = new ConversationViewModel(provider, TimeZoneInfo.Utc, new FixedClock());
        var auto = new AutoReadController(
            () => window.SelectedThread?.Row.Key,
            key => window.SelectedThread is { } open && open.Row.Key == key ? open.Row.IsUnread : null,
            keys => _ = window.ActAsync(ThreadAction.MarkRead, keys));
        var opener = new ConversationOpener(reader, auto);
        window.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(MainWindowViewModel.SelectedThread))
            {
                return;
            }

            if (throughTheOpener)
            {
                opener.Selected(window.SelectedThread?.Row.Key);
            }
            else
            {
                // The reader alone must also survive the list raising the selection again for the same key.
                reader.Show(window.SelectedThread?.Row.Key);
                auto.FocusChanged();
            }
        };

        window.SelectThread(unread);
        Assert.IsType<ConversationPhase.Loading>(reader.Phase);

        // The mark-as-read ran on selection and the list now holds a new, read row for the same conversation.
        await Task.Yield();
        Assert.Equal([unread], store.MarkedRead);
        Assert.False(window.SelectedThread!.Row.IsUnread);
        Assert.Equal(unread, window.SelectedThread.Key);
        Assert.Equal(unread, window.Navigation.SelectedThread);

        provider.Release();
        await reader.LoadTask;
        Assert.IsType<ConversationPhase.Loaded>(reader.Phase);
        Assert.Single(store.MarkedRead);
    }

    [Fact]
    public async Task ARefreshedRowForTheOpenConversationDoesNotCancelItsLoad()
    {
        var provider = new GatedProvider(Content(Message("m1")));
        var reader = new ConversationViewModel(provider, TimeZoneInfo.Utc, new FixedClock());
        reader.Show(Key);
        reader.Show(Key);
        provider.Release();
        await reader.LoadTask;
        Assert.IsType<ConversationPhase.Loaded>(reader.Phase);
    }

    [Fact]
    public void TheOpenerActsOnlyWhenTheConversationChanges()
    {
        var provider = new FixtureProvider(Content(Message("m1")));
        var reader = new ConversationViewModel(provider, TimeZoneInfo.Utc, new FixedClock());
        var opener = new ConversationOpener(reader);
        Assert.True(opener.Selected(Key));
        Assert.False(opener.Selected(Key));
        Assert.True(opener.Selected(null));
        Assert.True(opener.Selected(Key));
    }

    /// <summary>The fixture mailbox that behaves like the live store: marking a thread read changes its row and raises Changed.</summary>
    private sealed class MarkingStore : ILiveMailSource
    {
        private readonly FixtureMailSource _inner = new();
        private readonly HashSet<ThreadKey> _read = [];

        public event EventHandler? Changed;

        public List<ThreadKey> MarkedRead { get; } = [];

        public DateTimeOffset Now => _inner.Now;

        public SyncStatus Footer => SyncStatus.Synced(_inner.Now);

        public IReadOnlyList<RailAccount> Accounts() => _inner.Accounts();

        public IReadOnlyList<MailboxItem> Mailboxes() => _inner.Mailboxes();

        public IReadOnlyList<SidebarLabel> Labels(AccountId account) => _inner.Labels(account);

        public IReadOnlyList<ThreadRow> Threads(ThreadQuery query) =>
            [.. _inner.Threads(query).Select(row => _read.Contains(row.Key) ? row with { IsUnread = false } : row)];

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
            if (action.Kind == ThreadActionKind.MarkRead)
            {
                foreach (var key in keys)
                {
                    MarkedRead.Add(key);
                    _read.Add(key);
                }

                Changed?.Invoke(this, EventArgs.Empty);
            }

            return Task.FromResult<UndoToken?>(null);
        }

        public Task<UndoToken?> SetLabelAsync(string labelId, bool applied, IReadOnlyList<ThreadKey> keys) => Task.FromResult<UndoToken?>(null);

        public Task<UndoToken?> MoveAsync(IReadOnlyList<ThreadKey> keys, string labelId) => Task.FromResult<UndoToken?>(null);

        public Task UndoAsync(UndoToken token) => Task.CompletedTask;
    }
}
