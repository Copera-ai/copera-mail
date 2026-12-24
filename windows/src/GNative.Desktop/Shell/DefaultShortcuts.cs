namespace GNative.Desktop.Shell;

/// <summary>Which of the three shortcut sets is chosen (Settings > Shortcuts).</summary>
public enum ShortcutSetKind
{
    Gnative,
    AppleMail,
    Gmail,
}

/// <summary>
/// The three shortcut sets as Windows tables: the Mac's command key is Ctrl, its control key is Ctrl+Alt, and Go to Mailbox (the Mac's
/// command+1 to 7) moves to Alt+1 to 7 because Ctrl+1 to 9 and Ctrl+0 are the account keys on Windows. This is the shell's default;
/// the Preferences part can replace it with its own table through <see cref="IShortcutSource"/>.
/// </summary>
public static class DefaultShortcuts
{
    private const ShellModifiers Ctrl = ShellModifiers.Ctrl;
    private const ShellModifiers Alt = ShellModifiers.Alt;
    private const ShellModifiers Shift = ShellModifiers.Shift;

    private static readonly ShellBinding[] Menu =
    [
        new(AppCommand.NewMessage, new("n", Ctrl)),
        new(AppCommand.Reply, new("r", Ctrl)),
        new(AppCommand.ReplyAll, new("r", Ctrl | Shift)),
        new(AppCommand.Forward, new("f", Ctrl | Shift)),
        new(AppCommand.Archive, new("a", Ctrl | Alt)),
        new(AppCommand.Trash, new(ShellStroke.Backspace, Ctrl)),
        new(AppCommand.MarkUnread, new("u", Ctrl | Shift)),
        new(AppCommand.Star, new("l", Ctrl | Shift)),
        new(AppCommand.EditLabels, new("l", Ctrl)),
        new(AppCommand.MoveTo, new("m", Ctrl | Shift)),
        new(AppCommand.MessageSearch, new("f", Ctrl | Alt)),
        new(AppCommand.GoToFolder, new("o", Ctrl | Shift)),
        new(AppCommand.GoInbox, new("1", Alt)),
        new(AppCommand.GoStarred, new("2", Alt)),
        new(AppCommand.GoDrafts, new("3", Alt)),
        new(AppCommand.GoSent, new("4", Alt)),
        new(AppCommand.GoAllMail, new("5", Alt)),
        new(AppCommand.GoSpam, new("6", Alt)),
        new(AppCommand.GoTrash, new("7", Alt)),
    ];

    private static readonly ShellBinding[] Accounts =
    [
        .. Enumerable.Range(1, 9).Select(number => new ShellBinding(AppCommand.SwitchAccount(number), new(number.ToString(System.Globalization.CultureInfo.InvariantCulture), Ctrl))),
        new(AppCommand.ShowAllAccounts, new("0", Ctrl)),
    ];

    private static readonly ShellBinding[] AppleMail =
    [
        .. Menu,
        new(AppCommand.NextConversation, new("]", Ctrl)),
        new(AppCommand.PreviousConversation, new("[", Ctrl)),
    ];

    private static readonly ShellBinding[] GmailBindings =
    [
        .. Menu,
        new(AppCommand.NewMessage, new("c")),
        new(AppCommand.Reply, new("r")),
        new(AppCommand.ReplyAll, new("a")),
        new(AppCommand.Forward, new("f")),
        new(AppCommand.Archive, new("e")),
        new(AppCommand.Trash, new("#")),
        new(AppCommand.NextConversation, new("j")),
        new(AppCommand.PreviousConversation, new("k")),
        new(AppCommand.Star, new("s")),
        new(AppCommand.MarkUnread, new("u")),
        new(AppCommand.MessageSearch, new("/")),
        new(AppCommand.GoInbox, new("g"), "i"),
        new(AppCommand.GoStarred, new("g"), "s"),
        new(AppCommand.GoDrafts, new("g"), "d"),
        new(AppCommand.GoSent, new("g"), "t"),
        new(AppCommand.GoAllMail, new("g"), "a"),
    ];

    public static BindingTable Gnative() => new([.. Menu, .. Accounts], usesSingleKeys: false);

    public static BindingTable Apple() => new([.. AppleMail, .. Accounts], usesSingleKeys: false);

    public static BindingTable Gmail() => new([.. GmailBindings, .. Accounts], usesSingleKeys: true);

    public static BindingTable For(ShortcutSetKind kind) => kind switch
    {
        ShortcutSetKind.Gnative => Gnative(),
        ShortcutSetKind.AppleMail => Apple(),
        ShortcutSetKind.Gmail => Gmail(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static IEnumerable<(string Name, BindingTable Table)> All() => [("gnative", Gnative()), ("appleMail", Apple()), ("gmail", Gmail())];
}
