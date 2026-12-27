using GNative.Core.Mail;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
using GNative.Desktop.Navigation;
using GNative.Desktop.Shell;
using GNative.Desktop.Updates;
using GNative.Desktop.Views;

namespace GNative.Desktop.ViewModels;

/// <summary>
/// State of the main window: the rail, the sidebar, the thread list and the reader header. Selection is by stable id
/// (account id plus mailbox plus thread id) and lives in <see cref="NavigationState"/>.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IMailSource _source;
    private readonly TimeZoneInfo _zone;
    private readonly Func<AccountId, AccountTint> _tintOf;
    private readonly HashSet<AccountId> _expandedAccounts = [];
    private readonly AccountViewStore _viewStore;
    private IReadOnlyList<ViewItemViewModel> _views = [];
    private IReadOnlyList<RailAccount> _accountList = [];
    private List<ThreadRow> _rows = [];
    private ThreadListEntry? _selectedEntry;
    private int _selectedPosition = -1;
    private bool _rebuilding;
    private ListFilter _filter = ListFilter.All;
    private ListSort _sort = ListSort.Newest;

    private IReadOnlyList<AccountItemViewModel> _accounts = [];
    private AllAccountsItemViewModel? _allAccounts;
    private IReadOnlyList<SidebarItemViewModel> _sidebarItems = [];
    private EntryList _entries = new();
    private readonly Func<ThreadRow, ThreadRowViewModel> _makeRow;
    private string _sidebarTitle = string.Empty;
    private string _sidebarSubtitle = string.Empty;
    private string _listTitle = string.Empty;
    private string _listSubtitle = string.Empty;
    private string _footerText = string.Empty;
    private string _searchPlaceholder = string.Empty;
    private string _positionText = string.Empty;
    private ThreadRowViewModel? _selectedThread;
    private AccountScope _shownScope;
    private MailboxSelection? _shownMailbox;
    private ListFilter _shownFilter;

    public MainWindowViewModel(IMailSource source, TimeZoneInfo zone, Func<AccountId, AccountTint> tintOf, UpdatesModel? updates = null, AccountViewStore? views = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(tintOf);
        _source = source;
        _zone = zone;
        _tintOf = tintOf;
        Updates = updates ?? new UpdatesModel(new NoUpdates(), "0.0.0");
        _makeRow = RowOf;
        _accountList = source.Accounts();
        Navigation = new NavigationState(_accountList.Select(account => account.Id));
        _viewStore = views ?? new AccountViewStore();
        _ = _viewStore.Prune([.. _accountList.Select(account => account.Id)]);
        Navigation.Changed += (_, _) => OnNavigationChanged();
        Filters = [.. Enum.GetValues<ListFilter>()];
        Rebuild();
        HookLiveSource();
    }

    public NavigationState Navigation { get; }

    /// <summary>The "Restart to update" item and the preview label.</summary>
    public UpdatesModel Updates { get; }

    public IReadOnlyList<ListFilter> Filters { get; }

    public IReadOnlyList<AccountItemViewModel> Accounts
    {
        get => _accounts;
        private set => Set(ref _accounts, value);
    }

    public AllAccountsItemViewModel? AllAccounts
    {
        get => _allAccounts;
        private set => Set(ref _allAccounts, value);
    }

    public bool ShowsAllAccounts => _accountList.Count > 1;

    /// <summary>The saved views, in rail order (their circles sit under "all accounts").</summary>
    public IReadOnlyList<ViewItemViewModel> Views
    {
        get => _views;
        private set => Set(ref _views, value);
    }

    public bool HasViews => _views.Count > 0;

    /// <summary>A view needs two accounts to group.</summary>
    public bool CanAddView => _accountList.Count >= AccountView.MinMembers;

    public string? AddViewDisabledReason => CanAddView ? null : "Add a second account first";

    /// <summary>The views file could not be read, so this session's views are not saved (the unreadable file is left as it is).</summary>
    public bool ViewsAreNotSaved => _viewStore.IsPersistenceBlocked;

    public IReadOnlyList<SidebarItemViewModel> SidebarItems
    {
        get => _sidebarItems;
        private set => Set(ref _sidebarItems, value);
    }

    public string SidebarTitle
    {
        get => _sidebarTitle;
        private set => Set(ref _sidebarTitle, value);
    }

    public string SidebarSubtitle
    {
        get => _sidebarSubtitle;
        private set => Set(ref _sidebarSubtitle, value);
    }

    public string ListTitle
    {
        get => _listTitle;
        private set => Set(ref _listTitle, value);
    }

    public string ListSubtitle
    {
        get => _listSubtitle;
        private set => Set(ref _listSubtitle, value);
    }

    public string FooterText
    {
        get => _footerText;
        private set => Set(ref _footerText, value);
    }

    public string SearchPlaceholder
    {
        get => _searchPlaceholder;
        private set => Set(ref _searchPlaceholder, value);
    }

    /// <summary>
    /// The flat list: day titles and conversations. A full rebuild swaps the instance; a refresh edits it in place
    /// (see <see cref="Refresh"/>), so the view keeps its scroll position and the rows that did not change.
    /// </summary>
    public IReadOnlyList<ThreadListEntry> Entries => _entries;

    /// <summary>The list entry of the open conversation, or null.</summary>
    public ThreadListEntry? SelectedEntry => _selectedEntry;

    /// <summary>Raised just before a refresh edits the list in place (the view picks how the scroll position reacts).</summary>
    public event EventHandler? EntriesUpdating;

    public ListFilter Filter => _filter;

    public string SortText => $"{_sort.Title()} {_sort.Arrow()}";

    /// <summary>The conversation open in the reader, or null.</summary>
    public ThreadRowViewModel? SelectedThread
    {
        get => _selectedThread;
        private set
        {
            if (Set(ref _selectedThread, value))
            {
                Raise(nameof(HasSelection));
                Raise(nameof(ShowsReaderActions));
                Raise(nameof(ReaderSubject));
                Raise(nameof(ReaderSender));
                Raise(nameof(ReaderMeta));
                Raise(nameof(ReaderAccountName));
                Raise(nameof(ReaderAccountTintKey));
                Raise(nameof(ReaderMailboxChip));
            }
        }
    }

    public bool HasSelection => _selectedThread is not null;

    /// <summary>The reader toolbar shows Archive and Move to Trash while a conversation is open (they do nothing on the fixture mailbox).</summary>
    public bool ShowsReaderActions => _selectedThread is not null;

    public bool HasNoSelection => _selectedThread is null;

    public string ReaderSubject => _selectedThread?.Row.Subject ?? string.Empty;

    public string ReaderSender => _selectedThread?.Row.SenderName ?? string.Empty;

    public string ReaderMeta
    {
        get
        {
            if (_selectedThread is not { } thread)
            {
                return string.Empty;
            }

            var count = thread.Row.MessageCount;
            var messages = count == 1 ? "1 message" : $"{count} messages";
            return $"{messages}, latest {ThreadDateFormatter.Text(thread.Row.Date, _source.Now, _zone)}";
        }
    }

    public string ReaderAccountName =>
        _selectedThread is { } thread ? _accountList.FirstOrDefault(a => a.Id == thread.Key.Account)?.Name ?? string.Empty : string.Empty;

    public string ReaderAccountTintKey =>
        _selectedThread is { } thread ? TintKeys.For(_tintOf(thread.Key.Account)) : TintKeys.For(AccountPalette.Entries[0].Tint);

    public string ReaderMailboxChip => Navigation.Mailbox switch
    {
        MailboxSelection.SystemBox box => box.Mailbox.Title(),
        MailboxSelection.LabelBox label => LabelName(label.Account, label.LabelId),
        _ => string.Empty,
    };

    public string PositionText
    {
        get => _positionText;
        private set => Set(ref _positionText, value);
    }

    // Shell (tray, menus, notifications)

    /// <summary>The accounts of the rail with their unread counts, in rail order.</summary>
    public IReadOnlyList<RailAccount> RailAccounts => _accountList;

    public string TintKeyOf(AccountId account) => TintKeys.For(_tintOf(account));

    /// <summary>Every folder the "Go to Folder" panel can open: the system mailboxes and the labels of every account.</summary>
    public IReadOnlyList<FolderChoice> FolderChoices() =>
        FolderChoice.All(_accountList, _source.Labels, TintKeyOf, Navigation.Scope);

    /// <summary>Opens a folder picked in the panel: a label switches to its account; a system mailbox keeps the scope on screen.</summary>
    public void GoToFolder(FolderChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        Navigation.SelectScope(choice.Scope);
        Navigation.SelectMailbox(choice.Mailbox);
    }

    /// <summary>
    /// A click on a notification: that account, that mailbox, that conversation. Always names the account; an account that is gone
    /// (removed since the notification was posted) changes nothing.
    /// </summary>
    public bool Apply(NavigationIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (!_accountList.Any(account => account.Id == intent.Account))
        {
            return false;
        }

        Navigation.SelectScope(AccountScope.ForAccount(intent.Account));
        Navigation.SelectMailbox(intent.Mailbox);
        SelectThread(intent.Key);
        return Navigation.SelectedThread == intent.Key;
    }

    // Navigation

    public void SelectAllAccounts() => Navigation.SelectScope(AccountScope.All);

    public void SelectAccount(AccountId account) => Navigation.SelectScope(AccountScope.ForAccount(account));

    public void SelectView(AccountViewId id)
    {
        if (_viewStore.Views.FirstOrDefault(view => view.Id == id) is { } view)
        {
            Navigation.SelectScope(AccountScope.ForView(view));
        }
    }

    // Views

    public ViewEditorModel NewViewEditor() => new(this, null, _accountList, account => TintKeys.For(_tintOf(account)));

    public ViewEditorModel? EditViewEditor(AccountViewId id) =>
        _viewStore.Views.FirstOrDefault(view => view.Id == id) is { } view
            ? new ViewEditorModel(this, view, _accountList, account => TintKeys.For(_tintOf(account)))
            : null;

    /// <summary>Saves a new view and opens it. Throws <see cref="AccountViewException"/> when a rule fails (nothing is changed).</summary>
    public AccountView CreateView(string name, IReadOnlyList<AccountId> members)
    {
        var view = _viewStore.Create(name, members, RailOrder());
        Navigation.SelectScope(AccountScope.ForView(view));
        Refresh();
        return view;
    }

    public AccountView UpdateView(AccountViewId id, string name, IReadOnlyList<AccountId> members)
    {
        var view = _viewStore.Update(id, name, members, RailOrder());
        Navigation.RefreshView(view);
        Refresh();
        return view;
    }

    /// <summary>Deletes the view (no mail is touched). When it was on screen the window goes to all accounts.</summary>
    public void DeleteView(AccountViewId id)
    {
        if (_viewStore.Delete(id))
        {
            Navigation.RemoveView(id);
            Refresh();
        }
    }

    /// <summary>"Mark all as read" of a view: every unread conversation in its members' inboxes.</summary>
    public void MarkViewRead(AccountViewId id)
    {
        if (_viewStore.Views.FirstOrDefault(view => view.Id == id) is { } view)
        {
            _source.MarkInboxRead(view.AccountIds);
            Refresh();
        }
    }

    /// <summary>
    /// An account was removed (the future sign-out flow calls this once the source stopped listing it): it leaves every view, a view
    /// left with fewer than two accounts is deleted, and a window that showed it falls back to all accounts.
    /// </summary>
    public void RemoveAccount(AccountId account)
    {
        Navigation.RemoveAccount(account);
        var result = _viewStore.Prune(Navigation.AccountIds);
        foreach (var gone in result.Deleted)
        {
            Navigation.RemoveView(gone);
        }

        foreach (var view in result.Views)
        {
            Navigation.RefreshView(view);
        }

        Refresh();
    }

    private IReadOnlyList<AccountId> RailOrder() => [.. _accountList.Select(account => account.Id)];

    /// <summary>Ctrl+1 to Ctrl+9 jump to the account at that rail position; Ctrl+0 shows all accounts.</summary>
    public void SelectAccountAtRailIndex(int index)
    {
        if (index == 0)
        {
            SelectAllAccounts();
        }
        else if (index > 0 && index <= _accountList.Count)
        {
            SelectAccount(_accountList[index - 1].Id);
        }
    }

    public void SelectMailbox(MailboxSelection mailbox) => Navigation.SelectMailbox(mailbox);

    public void SelectThread(ThreadKey key)
    {
        if (PositionOf(key) >= 0)
        {
            ClearChecked();
            _anchor = key;
            Navigation.SelectThread(key);
        }
    }

    /// <summary>J and K, and the reader's chevrons: moves the open conversation by <paramref name="offset"/> rows.</summary>
    public void MoveFocus(int offset)
    {
        if (_entries.Count == 0 || offset == 0)
        {
            return;
        }

        ClearChecked();

        // The displayed order: the list groups by day, so a pinned old thread is not at the top. Titles are skipped.
        var step = Math.Sign(offset);
        var position = Navigation.SelectedThread is { } key ? PositionOf(key) : -1;
        if (position < 0)
        {
            position = step > 0 ? -1 : _entries.Count;
        }

        for (var moved = 0; moved < Math.Abs(offset); moved++)
        {
            var next = position + step;
            while (next >= 0 && next < _entries.Count && _entries[next].IsHeader)
            {
                next += step;
            }

            if (next < 0 || next >= _entries.Count)
            {
                if (position < 0 || position >= _entries.Count)
                {
                    position = Math.Clamp(position, 0, _entries.Count - 1);
                    while (_entries[position].IsHeader)
                    {
                        position -= step;
                    }
                }

                break;
            }

            position = next;
        }

        if (_entries[position].Key is { } target)
        {
            Navigation.SelectThread(target);
        }
    }

    /// <summary>
    /// The source has new data (a conversation arrived): shows it. The list is edited in place by stable id: rows that did not
    /// change keep their entry and view model, the open conversation stays open and the view keeps its scroll position.
    /// </summary>
    public void Refresh()
    {
        LoadRows();
        DropMissingSelection();
        BuildRail();
        BuildSidebar();
        BuildList(incremental: true);
        BuildReader();
    }

    public void SetFilter(ListFilter filter)
    {
        if (filter == _filter)
        {
            return;
        }

        _filter = filter;
        Raise(nameof(Filter));
        _shownFilter = filter;
        LoadRows();
        DropMissingSelection();
        BuildList(incremental: false);
        BuildReader();
    }

    public void ToggleAccountGroup(AccountId account)
    {
        if (!_expandedAccounts.Remove(account))
        {
            _expandedAccounts.Add(account);
        }

        BuildSidebar();
    }

    // Building

    /// <summary>
    /// A new conversation in the same list only moves the selection (the list keeps its scroll position and keyboard
    /// focus); a new scope or mailbox rebuilds everything.
    /// </summary>
    private void OnNavigationChanged()
    {
        if (_rebuilding)
        {
            return; // Rebuild is dropping a hidden conversation itself and builds everything right after.
        }

        if (Navigation.Scope == _shownScope && Navigation.Mailbox == _shownMailbox && _filter == _shownFilter)
        {
            BuildReader();
        }
        else
        {
            ClearSearchForNavigation();
            Rebuild();
        }
    }

    private void Rebuild()
    {
        (_shownScope, _shownMailbox, _shownFilter) = (Navigation.Scope, Navigation.Mailbox, _filter);
        if (_checked.Count > 0)
        {
            _checked.Clear();
            RaiseChecked();
        }

        _anchor = null;
        LoadRows();
        DropMissingSelection();
        BuildRail();
        BuildSidebar();
        BuildList(incremental: false);
        BuildReader();
    }

    private void LoadRows()
    {
        _accountList = _source.Accounts();
        Navigation.Reconcile(_accountList.Select(account => account.Id));
        _rows = [.. _source.Threads(CurrentQuery())];
        PruneChecked();
    }

    /// <summary>
    /// A remembered conversation that is no longer in the list is dropped (the route is saved by the state). The Changed event
    /// that raises is ignored: the build that follows covers it.
    /// </summary>
    private void DropMissingSelection()
    {
        if (Navigation.SelectedThread is { } open && !IsListLoading && _rows.All(row => row.Key != open))
        {
            _rebuilding = true;
            try
            {
                // An archived or trashed conversation hands the reader to its neighbour (see PrepareAdvance).
                if (_advance is { } advance && advance.From == open && _rows.Any(row => row.Key == advance.To))
                {
                    Navigation.SelectThread(advance.To);
                }
                else
                {
                    Navigation.ClearSelection();
                }

                _advance = null;
            }
            finally
            {
                _rebuilding = false;
            }
        }
    }

    private int PositionOf(ThreadKey key)
    {
        var count = _entries.Count;
        if (count == 0)
        {
            return -1;
        }

        // Selection moves one row at a time, so the last position found is almost always next to the next one.
        var hint = Math.Clamp(_selectedPosition, 0, count - 1);
        for (var distance = 0; distance < count; distance++)
        {
            var after = hint + distance;
            if (after < count && _entries[after].Key == key)
            {
                return _selectedPosition = after;
            }

            var before = hint - distance;
            if (distance > 0 && before >= 0 && _entries[before].Key == key)
            {
                return _selectedPosition = before;
            }

            if (after >= count && before < 0)
            {
                break;
            }
        }

        return -1;
    }

    /// <summary>Marks the entry of the open conversation (and unmarks the previous one) without touching any other row.</summary>
    private void SyncSelectedEntry()
    {
        var position = Navigation.SelectedThread is { } key ? PositionOf(key) : -1;
        var next = position >= 0 ? _entries[position] : null;
        if (ReferenceEquals(next, _selectedEntry))
        {
            return;
        }

        if (_selectedEntry is { HasViewModel: true } old)
        {
            old.Thread!.IsSelected = false;
        }

        _selectedEntry = next;
        if (next is not null)
        {
            next.Thread!.IsSelected = true;
        }
    }
}
