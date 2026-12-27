namespace GNative.Core.Preferences;

/// <summary>Modifier keys as the shared table names them (the Mac's names; see <see cref="WindowsKeys"/> for what each is on Windows).</summary>
[Flags]
public enum KeyModifiers
{
    None = 0,
    Command = 1,
    Option = 2,
    Control = 4,
    Shift = 8,
}

public enum ShortcutCommandKind
{
    NewMessage,
    Reply,
    ReplyAll,
    Forward,
    Archive,
    Trash,
    MarkUnread,
    Star,
    MoveTo,
    EditLabels,
    NextConversation,
    PreviousConversation,
    MessageSearch,
    GoToFolder,
    GoInbox,
    GoStarred,
    GoDrafts,
    GoSent,
    GoAllMail,
    GoSpam,
    GoTrash,
    SwitchAccount,
    ShowAllAccounts,
}

/// <summary>What a shortcut does. Account switching is separate from the three sets: Ctrl+1 to Ctrl+9 and Ctrl+0 are always on.</summary>
public readonly record struct ShortcutCommand(ShortcutCommandKind Kind, int Number = 0)
{
    public static ShortcutCommand NewMessage => new(ShortcutCommandKind.NewMessage);

    public static ShortcutCommand Reply => new(ShortcutCommandKind.Reply);

    public static ShortcutCommand ReplyAll => new(ShortcutCommandKind.ReplyAll);

    public static ShortcutCommand Forward => new(ShortcutCommandKind.Forward);

    public static ShortcutCommand Archive => new(ShortcutCommandKind.Archive);

    public static ShortcutCommand Trash => new(ShortcutCommandKind.Trash);

    public static ShortcutCommand MarkUnread => new(ShortcutCommandKind.MarkUnread);

    public static ShortcutCommand Star => new(ShortcutCommandKind.Star);

    public static ShortcutCommand MoveTo => new(ShortcutCommandKind.MoveTo);

    public static ShortcutCommand EditLabels => new(ShortcutCommandKind.EditLabels);

    public static ShortcutCommand NextConversation => new(ShortcutCommandKind.NextConversation);

    public static ShortcutCommand PreviousConversation => new(ShortcutCommandKind.PreviousConversation);

    public static ShortcutCommand MessageSearch => new(ShortcutCommandKind.MessageSearch);

    public static ShortcutCommand GoToFolder => new(ShortcutCommandKind.GoToFolder);

    public static ShortcutCommand GoInbox => new(ShortcutCommandKind.GoInbox);

    public static ShortcutCommand GoStarred => new(ShortcutCommandKind.GoStarred);

    public static ShortcutCommand GoDrafts => new(ShortcutCommandKind.GoDrafts);

    public static ShortcutCommand GoSent => new(ShortcutCommandKind.GoSent);

    public static ShortcutCommand GoAllMail => new(ShortcutCommandKind.GoAllMail);

    public static ShortcutCommand GoSpam => new(ShortcutCommandKind.GoSpam);

    public static ShortcutCommand GoTrash => new(ShortcutCommandKind.GoTrash);

    public static ShortcutCommand ShowAllAccounts => new(ShortcutCommandKind.ShowAllAccounts);

    public static ShortcutCommand SwitchAccount(int number) => new(ShortcutCommandKind.SwitchAccount, number);

    /// <summary>The name in the shortcut list; null for the account keys (always on, not listed).</summary>
    public string? SettingsTitle => Kind switch
    {
        ShortcutCommandKind.NewMessage => "New Message",
        ShortcutCommandKind.Reply => "Reply",
        ShortcutCommandKind.ReplyAll => "Reply All",
        ShortcutCommandKind.Forward => "Forward",
        ShortcutCommandKind.Archive => "Archive",
        ShortcutCommandKind.Trash => "Move to Trash",
        ShortcutCommandKind.MarkUnread => "Mark as Unread",
        ShortcutCommandKind.Star => "Add Star",
        ShortcutCommandKind.MoveTo => "Move To…",
        ShortcutCommandKind.EditLabels => "Edit Labels…",
        ShortcutCommandKind.NextConversation => "Next Conversation",
        ShortcutCommandKind.PreviousConversation => "Previous Conversation",
        ShortcutCommandKind.MessageSearch => "Message Search",
        ShortcutCommandKind.GoToFolder => "Go to Folder…",
        ShortcutCommandKind.GoInbox => "Go to Inbox",
        ShortcutCommandKind.GoStarred => "Go to Starred",
        ShortcutCommandKind.GoDrafts => "Go to Drafts",
        ShortcutCommandKind.GoSent => "Go to Sent",
        ShortcutCommandKind.GoAllMail => "Go to All Mail",
        ShortcutCommandKind.GoSpam => "Go to Spam",
        ShortcutCommandKind.GoTrash => "Go to Trash",
        _ => null,
    };
}

/// <summary>A key and its modifiers. <see cref="Key"/> is the character as typed without modifiers ("e", "1", "⌫").</summary>
public readonly record struct KeyStroke(string Key, KeyModifiers Modifiers = KeyModifiers.None);

/// <summary>What a binding is looked up by.</summary>
public readonly record struct BindingKey(KeyStroke Stroke, string? Then = null);

/// <summary>One binding. A Gmail chord is <c>g</c> then <c>i</c>: <see cref="Stroke"/> is the first key and <see cref="Then"/> the second.</summary>
public readonly record struct ShortcutBinding(ShortcutCommand Command, KeyStroke Stroke, string? Then = null)
{
    /// <summary>Single plain keys only apply with the list or the conversation focused, never in a text field.</summary>
    public bool IsSingleKey => Stroke.Modifiers == KeyModifiers.None;

    public BindingKey LookupKey => new(Stroke, Then);
}

public static class ShortcutTable
{
    private const KeyModifiers Cmd = KeyModifiers.Command;

    /// <summary>The menu shortcuts (Copera Mail's own set, ported from the legacy menu).</summary>
    private static readonly ShortcutBinding[] Menu =
    [
        new(ShortcutCommand.NewMessage, new("n", Cmd)),
        new(ShortcutCommand.Reply, new("r", Cmd)),
        new(ShortcutCommand.ReplyAll, new("r", Cmd | KeyModifiers.Shift)),
        new(ShortcutCommand.Forward, new("f", Cmd | KeyModifiers.Shift)),
        new(ShortcutCommand.Archive, new("a", Cmd | KeyModifiers.Control)),
        new(ShortcutCommand.Trash, new("⌫", Cmd)),
        new(ShortcutCommand.MarkUnread, new("u", Cmd | KeyModifiers.Shift)),
        new(ShortcutCommand.Star, new("l", Cmd | KeyModifiers.Shift)),
        new(ShortcutCommand.EditLabels, new("l", Cmd)),
        new(ShortcutCommand.MoveTo, new("m", Cmd | KeyModifiers.Shift)),
        new(ShortcutCommand.MessageSearch, new("f", Cmd | KeyModifiers.Option)),
        new(ShortcutCommand.GoToFolder, new("o", Cmd | KeyModifiers.Shift)),
        new(ShortcutCommand.GoInbox, new("1", Cmd)),
        new(ShortcutCommand.GoStarred, new("2", Cmd)),
        new(ShortcutCommand.GoDrafts, new("3", Cmd)),
        new(ShortcutCommand.GoSent, new("4", Cmd)),
        new(ShortcutCommand.GoAllMail, new("5", Cmd)),
        new(ShortcutCommand.GoSpam, new("6", Cmd)),
        new(ShortcutCommand.GoTrash, new("7", Cmd)),
    ];

    /// <summary>Apple Mail's set: the menu keys plus Mail's next and previous message.</summary>
    private static readonly ShortcutBinding[] AppleMail =
    [
        .. Menu,
        new(ShortcutCommand.NextConversation, new("]", Cmd)),
        new(ShortcutCommand.PreviousConversation, new("[", Cmd)),
    ];

    /// <summary>Gmail's single keys and <c>g</c> chords, on top of the menu.</summary>
    private static readonly ShortcutBinding[] Gmail =
    [
        .. Menu,
        new(ShortcutCommand.NewMessage, new("c")),
        new(ShortcutCommand.Reply, new("r")),
        new(ShortcutCommand.ReplyAll, new("a")),
        new(ShortcutCommand.Forward, new("f")),
        new(ShortcutCommand.Archive, new("e")),
        new(ShortcutCommand.Trash, new("#")),
        new(ShortcutCommand.NextConversation, new("j")),
        new(ShortcutCommand.PreviousConversation, new("k")),
        new(ShortcutCommand.Star, new("s")),
        new(ShortcutCommand.MarkUnread, new("u")),
        new(ShortcutCommand.MessageSearch, new("/")),
        new(ShortcutCommand.GoInbox, new("g"), "i"),
        new(ShortcutCommand.GoStarred, new("g"), "s"),
        new(ShortcutCommand.GoDrafts, new("g"), "d"),
        new(ShortcutCommand.GoSent, new("g"), "t"),
        new(ShortcutCommand.GoAllMail, new("g"), "a"),
    ];

    /// <summary>Control+1 to Control+9 switch to the n-th account in the bar and Control+0 shows all of them, in every set.</summary>
    public static IReadOnlyList<ShortcutBinding> Accounts { get; } =
    [
        .. Enumerable.Range(1, 9).Select(n => new ShortcutBinding(ShortcutCommand.SwitchAccount(n), new(n.ToString(System.Globalization.CultureInfo.InvariantCulture), KeyModifiers.Control))),
        new(ShortcutCommand.ShowAllAccounts, new("0", KeyModifiers.Control)),
    ];

    public static IReadOnlyList<ShortcutBinding> Bindings(ShortcutSet set) => set switch
    {
        ShortcutSet.AppleMail => [.. AppleMail, .. Accounts],
        ShortcutSet.Gmail => [.. Gmail, .. Accounts],
        _ => [.. Menu, .. Accounts],
    };

    public static ShortcutCommand? Command(KeyStroke stroke, string? then, ShortcutSet set)
    {
        foreach (var binding in Bindings(set))
        {
            if (binding.Stroke == stroke && binding.Then == then)
            {
                return binding.Command;
            }
        }

        return null;
    }

    /// <summary>Strokes that start a chord in the set (a key that waits for a second one).</summary>
    public static IReadOnlySet<KeyStroke> ChordPrefixes(ShortcutSet set) =>
        Bindings(set).Where(binding => binding.Then is not null).Select(binding => binding.Stroke).ToHashSet();
}

public static class ShortcutSetText
{
    public static string Title(this ShortcutSet set) => set switch
    {
        ShortcutSet.Gnative => "gnative",
        ShortcutSet.AppleMail => "Apple Mail",
        _ => "Gmail",
    };
}
