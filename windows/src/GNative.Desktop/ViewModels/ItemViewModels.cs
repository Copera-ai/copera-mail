using GNative.Core.Mail;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;

namespace GNative.Desktop.ViewModels;

/// <summary>Resource keys of the account colours (<c>GN.Tint.Tomato</c>): the app registers one brush per palette colour and theme.</summary>
public static class TintKeys
{
    public const string Prefix = "GN.Tint.";

    public static string For(AccountTint tint) => Prefix + (AccountPalette.NameOf(tint) ?? AccountPalette.Entries[0].Name);
}

/// <summary>One account of the rail.</summary>
public sealed class AccountItemViewModel : ObservableObject
{
    private bool _isActive;

    private RailAccount _account;

    public AccountItemViewModel(RailAccount account, AccountTint tint, int index)
    {
        _account = account;
        Tint = tint;
        TintKey = TintKeys.For(tint);
        Index = index;
    }

    /// <summary>The account's data. It changes in place (<see cref="Update"/>) while the rail keeps this item.</summary>
    public RailAccount Account => _account;

    /// <summary>True when the rail can keep this item for <paramref name="account"/>: same account, colour and place.</summary>
    public bool IsSameItem(RailAccount account, AccountTint tint, int index) =>
        _account.Id == account.Id && Tint == tint && Index == index;

    /// <summary>Takes fresh data of the same account (unread count, name, connection); raises only what changed.</summary>
    public void Update(RailAccount account)
    {
        if (_account == account)
        {
            return;
        }

        var unread = UnreadText;
        _account = account;
        Raise(nameof(Account));
        Raise(nameof(Name));
        Raise(nameof(Email));
        Raise(nameof(Initial));
        Raise(nameof(ToolTip));
        if (unread != UnreadText)
        {
            Raise(nameof(UnreadText));
        }

        Raise(nameof(AutomationName));
    }

    public AccountTint Tint { get; }

    public string TintKey { get; }

    /// <summary>Position in the rail, 1 based (the Ctrl+number shortcut).</summary>
    public int Index { get; }

    public string Name => Account.Name;

    public string Email => Account.Email;

    public string Initial => Account.Initial;

    public string? UnreadText => Counts.Capped(Account.Unread);

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public string AutomationName =>
        UnreadText is { } text ? $"{Account.Name}, {text} unread" : Account.Name;

    public string ToolTip => Index < 10 ? $"{Account.Name} ({Account.Email}), Ctrl+{Index}" : $"{Account.Name} ({Account.Email})";
}

/// <summary>One saved view of the rail: the view's letter inside a ring cut into one arc per member.</summary>
public sealed class ViewItemViewModel : ObservableObject
{
    private bool _isActive;

    private string? _unreadText;

    public ViewItemViewModel(AccountView view, IReadOnlyList<string> memberNames, IReadOnlyList<string> tintKeys, int unread)
    {
        View = view;
        MemberNames = memberNames;
        TintKeys = tintKeys;
        _unreadText = Counts.Capped(unread);
    }

    /// <summary>True when the rail can keep this item for a fresh one: the same view with the same members and colours.</summary>
    public bool IsSameItem(ViewItemViewModel fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        return View == fresh.View && MemberNames.SequenceEqual(fresh.MemberNames) && TintKeys.SequenceEqual(fresh.TintKeys);
    }

    public void UpdateUnread(ViewItemViewModel fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        if (Set(ref _unreadText, fresh.UnreadText, nameof(UnreadText)))
        {
            Raise(nameof(AutomationName));
        }
    }

    public AccountView View { get; }

    public string Name => View.Name;

    public string Initial => View.Initial;

    public IReadOnlyList<string> MemberNames { get; }

    /// <summary>Tints of the members, in rail order (one arc each).</summary>
    public IReadOnlyList<string> TintKeys { get; }

    /// <summary>The sum of the members' inbox unread counts, the number their own circles show.</summary>
    public string? UnreadText => _unreadText;

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public string AutomationName => UnreadText is { } text ? $"View {View.Name}, {text} unread" : $"View {View.Name}";

    public string ToolTip => $"{View.Name}: {string.Join(", ", MemberNames)}";
}

/// <summary>The "all accounts" entry pinned on top of the rail.</summary>
public sealed class AllAccountsItemViewModel : ObservableObject
{
    private bool _isActive;

    private string? _unreadText;

    public AllAccountsItemViewModel(IReadOnlyList<string> tintKeys, int unread)
    {
        TintKeys = tintKeys;
        _unreadText = Counts.Capped(unread);
    }

    public void UpdateUnread(AllAccountsItemViewModel fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        if (Set(ref _unreadText, fresh.UnreadText, nameof(UnreadText)))
        {
            Raise(nameof(AutomationName));
        }
    }

    /// <summary>Tints of the first three accounts (the three interlaced rings).</summary>
    public IReadOnlyList<string> TintKeys { get; }

    public string? UnreadText => _unreadText;

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public string AutomationName => UnreadText is { } text ? $"All accounts, {text} unread" : "All accounts";
}

public enum SidebarItemKind
{
    SectionTitle,
    Mailbox,
    Label,
    AccountGroup,
}

/// <summary>Which glyph a system mailbox wears.</summary>
public enum SidebarGlyph
{
    None,
    Inbox,
    Starred,
    Snoozed,
    Sent,
    Drafts,
    AllMail,
    Spam,
    Trash,
}

public sealed record TintedCount(string Text, string TintKey);

/// <summary>
/// One line of the sidebar: a section title, a mailbox, a label or an account group. Counts (and the accessible name that says them) change in
/// place (<see cref="UpdateCounts"/>); everything else is fixed for the life of the line, so a refresh whose lines are the same never
/// replaces the sidebar.
/// </summary>
public sealed class SidebarItemViewModel : ObservableObject
{
    private string? _countText;
    private IReadOnlyList<TintedCount> _tintedCounts = [];
    private string _automationName = string.Empty;

    public SidebarItemKind Kind { get; init; }

    public string Title { get; init; } = string.Empty;

    public SidebarGlyph Glyph { get; init; }

    public bool IsSelected { get; init; }

    /// <summary>A section title that starts a new block (extra space above).</summary>
    public bool SpaceBefore { get; init; }

    /// <summary>Indent step of a nested label.</summary>
    public int Depth { get; init; }

    public string? ColorHex { get; init; }

    /// <summary>Plain count in text-3, or null.</summary>
    public string? CountText
    {
        get => _countText;
        init => _countText = value;
    }

    /// <summary>Per-account counts in each account's colour (the "all accounts" scope).</summary>
    public IReadOnlyList<TintedCount> TintedCounts
    {
        get => _tintedCounts;
        init => _tintedCounts = value;
    }

    /// <summary>Colour dot of the account (favourites and account groups).</summary>
    public string? AccountTintKey { get; init; }

    public bool? IsExpanded { get; init; }

    public MailboxSelection? Mailbox { get; init; }

    public AccountId? Account { get; init; }

    public string AutomationName
    {
        get => _automationName;
        init => _automationName = value;
    }

    /// <summary>True when <paramref name="other"/> is the same line (same place, same look); only its counts may differ.</summary>
    public bool IsSameLine(SidebarItemViewModel other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Kind == other.Kind && Title == other.Title && Glyph == other.Glyph && IsSelected == other.IsSelected && SpaceBefore == other.SpaceBefore
            && Depth == other.Depth && ColorHex == other.ColorHex && AccountTintKey == other.AccountTintKey && IsExpanded == other.IsExpanded
            && Equals(Mailbox, other.Mailbox) && Account == other.Account;
    }

    /// <summary>Takes the counts of a fresh line for the same place (see <see cref="IsSameLine"/>); raises only what changed.</summary>
    public void UpdateCounts(SidebarItemViewModel fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        if (Set(ref _countText, fresh.CountText, nameof(CountText)))
        {
            Raise(nameof(HasCount));
        }

        if (!_tintedCounts.SequenceEqual(fresh.TintedCounts))
        {
            _tintedCounts = fresh.TintedCounts;
            Raise(nameof(TintedCounts));
            Raise(nameof(HasTintedCounts));
        }

        _ = Set(ref _automationName, fresh.AutomationName, nameof(AutomationName));
    }

    public bool IsTitle => Kind == SidebarItemKind.SectionTitle;

    public bool IsMailbox => Kind == SidebarItemKind.Mailbox;

    public bool IsLabel => Kind == SidebarItemKind.Label;

    public bool IsGroup => Kind == SidebarItemKind.AccountGroup;

    public bool IsClickable => !IsTitle;

    public bool HasTintedCounts => TintedCounts.Count > 0;

    public bool HasCount => CountText is not null;

    public bool HasAccountDot => AccountTintKey is not null && !IsGroup;

    public bool IsExpandedGroup => IsExpanded == true;

    public bool IsCollapsedGroup => IsGroup && IsExpanded == false;

    /// <summary>Left padding of the row: labels sit under their account, nested labels one step further in.</summary>
    public double IndentLeft => IsLabel ? (Depth * 16) + 20 : 10;
}

/// <summary>The small icon in front of a row's time.</summary>
public enum TimeIcon
{
    None,
    Snoozed,
    Scheduled,
}

/// <summary>One conversation row.</summary>
public sealed class ThreadRowViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isChecked;
    private ThreadRow _row;
    private string _timeText;
    private TimeIcon _timeIcon;

    public ThreadRowViewModel(ThreadRow row, string tintKey, string timeText, TimeIcon timeIcon, bool isSelected, bool isChecked = false)
    {
        _isChecked = isChecked;
        _row = row;
        TintKey = tintKey;
        _timeText = timeText;
        _timeIcon = timeIcon;
        _isSelected = isSelected;
    }

    public TimeIcon TimeIcon
    {
        get => _timeIcon;
        private set => Set(ref _timeIcon, value);
    }

    /// <summary>The conversation's data. It changes in place (see <see cref="Update"/>) while <see cref="Key"/> stays the same.</summary>
    public ThreadRow Row
    {
        get => _row;
        private set
        {
            if (Set(ref _row, value))
            {
                Raise(nameof(AutomationName));
            }
        }
    }

    public ThreadKey Key => Row.Key;

    public string TintKey { get; }

    public string TimeText
    {
        get => _timeText;
        private set => Set(ref _timeText, value);
    }

    /// <summary>
    /// Takes the new data of the same conversation (unread, star, labels, snippet, count, date). The row keeps its identity, so the list
    /// never sees an item replaced and keeps its selection.
    /// </summary>
    public void Update(ThreadRow row, string timeText, TimeIcon timeIcon)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Key != Key)
        {
            throw new ArgumentException("A row view model is updated only with data of its own conversation.", nameof(row));
        }

        TimeText = timeText;
        TimeIcon = timeIcon;
        Row = row;
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>One of several conversations chosen with Ctrl+click, Shift+click or Ctrl+A (drawn like the open one).</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    public string AutomationName
    {
        get
        {
            var state = Row.IsUnread ? "unread, " : string.Empty;
            return $"{state}{Row.SenderName}, {Row.Subject}";
        }
    }
}

/// <summary>
/// A section title or a conversation row of the flat list. A row's view model is created the first time something asks for it
/// (the list realizes a few dozen rows, not all of them), so a 50,000-row list costs 50,000 small entries and no more.
/// </summary>
public sealed class ThreadListEntry
{
    private readonly string _title;
    private ThreadRow? _row;
    private Func<ThreadRow, ThreadRowViewModel>? _factory;
    private ThreadRowViewModel? _thread;

    private ThreadListEntry(string title, ThreadRow? row, Func<ThreadRow, ThreadRowViewModel>? factory, ThreadRowViewModel? thread)
    {
        _title = title;
        _row = row;
        _factory = factory;
        _thread = thread;
    }

    public static ThreadListEntry Header(string title) => new(title, null, null, null);

    public static ThreadListEntry ForThread(ThreadRowViewModel thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        return new(string.Empty, thread.Row, null, thread);
    }

    /// <summary>A row whose view model is made by <paramref name="factory"/> on first use.</summary>
    public static ThreadListEntry ForRow(ThreadRow row, Func<ThreadRow, ThreadRowViewModel> factory) => new(string.Empty, row, factory, null);

    public string Title => _title;

    /// <summary>The conversation's data, without creating its view model.</summary>
    public ThreadRow? Row => _row;

    /// <summary>Stable id of the conversation, or null for a title.</summary>
    public ThreadKey? Key => _row?.Key;

    public ThreadRowViewModel? Thread
    {
        get
        {
            if (_thread is null && _row is not null && _factory is not null)
            {
                _thread = _factory(_row);
                _factory = null;
            }

            return _thread;
        }
    }

    /// <summary>True once something asked for the view model (a realized row, a selection).</summary>
    public bool HasViewModel => _thread is not null;

    public bool IsHeader => _row is null;

    public bool IsThread => _row is not null;

    public double Height => IsHeader ? GnSize.GroupTitleHeight : GnSize.ThreadRowHeight;

    public string AutomationName => IsHeader ? Title : Thread!.AutomationName;

    /// <summary>
    /// The same conversation has new data: the entry (and its view model, when it has one) is kept and updated, never replaced.
    /// <paramref name="describe"/> gives the time text and icon the row shows.
    /// </summary>
    public void Update(ThreadRow row, Func<ThreadRow, (string Text, TimeIcon Icon)> describe)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(describe);
        if (_row is null || row.Key != _row.Key)
        {
            throw new InvalidOperationException("An entry is updated only with data of its own conversation.");
        }

        _row = row;
        if (_thread is not null)
        {
            var (text, icon) = describe(row);
            _thread.Update(row, text, icon);
        }
    }
}
