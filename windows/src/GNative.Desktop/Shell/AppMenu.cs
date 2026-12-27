using GNative.Desktop.Mail;

namespace GNative.Desktop.Shell;

/// <summary>One entry of the app's menus.</summary>
public abstract record MenuNode;

/// <summary>
/// A menu item. <see cref="Stroke"/> is the key the item shows; it is claimed (registered as an accelerator) only while the item is
/// <see cref="IsEnabled"/>, so a disabled item never swallows a key another view uses.
/// </summary>
public sealed record MenuItemNode(string Title, AppCommand Command, ShellStroke? Stroke, bool IsEnabled) : MenuNode
{
    public string? StrokeText => Stroke?.Display();
}

public sealed record MenuSeparatorNode : MenuNode;

/// <summary>A submenu, or a top-level menu of the menu bar.</summary>
public sealed record MenuGroupNode(string Title, IReadOnlyList<MenuNode> Items) : MenuNode
{
    /// <summary>Every item below this group, in order.</summary>
    public IEnumerable<MenuItemNode> AllItems() =>
        Items.SelectMany(node => node switch
        {
            MenuItemNode item => [item],
            MenuGroupNode group => group.AllItems(),
            _ => [],
        });
}

/// <summary>The menus of the main window (File, Edit, Format, View, Go, Message, Help).</summary>
public sealed record MenuBarModel(IReadOnlyList<MenuGroupNode> Menus)
{
    public IEnumerable<MenuItemNode> AllItems() => Menus.SelectMany(menu => menu.AllItems());

    /// <summary>The keys to register: every enabled item that has one.</summary>
    public IEnumerable<(ShellStroke Stroke, AppCommand Command)> Accelerators() =>
        AllItems().Where(item => item is { IsEnabled: true, Stroke: not null }).Select(item => (item.Stroke!.Value, item.Command));
}

/// <summary>
/// The menus of the app (AppMenuCommands.swift): the Mac's menu bar as a Windows menu, with Ctrl for the command key. System-owned
/// menus (Cut, Copy, Paste, Window list) stay with the controls; what is built here takes its keys from the shortcut set chosen in
/// Settings, so changing the set rebuilds it. An item is on only while something can do it (<see cref="MenuCommandCenter"/>).
/// </summary>
public static class AppMenu
{
    private const ShellModifiers Ctrl = ShellModifiers.Ctrl;
    private const ShellModifiers Alt = ShellModifiers.Alt;
    private const ShellModifiers Shift = ShellModifiers.Shift;

    /// <summary>The accounts the Go menu lists with Ctrl+1 to Ctrl+9.</summary>
    public const int MaxAccountItems = 9;

    public static MenuBarModel Build(IShortcutSource set, MenuCommandCenter center, IReadOnlyList<string> accountNames)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(accountNames);
        var builder = new Builder(set, center);
        return new MenuBarModel(
        [
            builder.File(),
            builder.Edit(),
            builder.Format(),
            builder.View(),
            builder.Go(accountNames),
            builder.Message(),
            builder.HelpMenu(),
        ]);
    }

    /// <summary>
    /// The menu of a right-click on a conversation (the Mac's swipe actions and Message menu, as a context menu): the same items, keys
    /// and on/off rules as the menu bar.
    /// </summary>
    public static MenuGroupNode ThreadContextMenu(IShortcutSource set, MenuCommandCenter center)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(center);
        return new Builder(set, center).ThreadContext();
    }

    /// <summary>The fixed keys of the menus (not driven by a shortcut set), for the clash check.</summary>
    public static IReadOnlyList<(AppCommand Command, ShellStroke Stroke)> FixedStrokes { get; } =
    [
        (AppCommand.NewMessageInWindow, new("n", Ctrl | Shift)),
        (AppCommand.OpenInNewWindow, new("o", Ctrl)),
        (AppCommand.AttachFiles, new("a", Ctrl | Shift)),
        (AppCommand.PrintConversation, new("p", Ctrl)),
        (AppCommand.Settings, new(",", Ctrl)),
        (AppCommand.InsertTemplate, new("/", Ctrl)),
        (AppCommand.RawSource, new("u", Ctrl | Alt)),
        (AppCommand.ExpandMessages, new("e", Ctrl | Shift)),
        (AppCommand.LightBackground, new("l", Ctrl | Alt)),
        (AppCommand.CcField, new("c", Ctrl | Alt)),
        (AppCommand.BccField, new("b", Ctrl | Alt)),
        (AppCommand.ToggleSidebar, new("s", Ctrl | Alt)),
        (AppCommand.ToggleViewingPane, new("v", Ctrl | Alt)),
        (AppCommand.MarkAllRead, new("u", Ctrl | Alt | Shift)),
        (AppCommand.ReportSpam, new(ShellStroke.Backspace, Ctrl | Alt)),
        (AppCommand.OpenInGmail, new("g", Ctrl | Alt)),
        (AppCommand.SendAgain, new(ShellStroke.Enter, Ctrl)),
        (AppCommand.SendAndArchive, new(ShellStroke.Enter, Ctrl | Shift)),
        (AppCommand.Format(FormatAction.Bold), new("b", Ctrl)),
        (AppCommand.Format(FormatAction.Italic), new("i", Ctrl)),
        (AppCommand.Format(FormatAction.Underline), new("u", Ctrl)),
        (AppCommand.Format(FormatAction.Bigger), new("=", Ctrl)),
        (AppCommand.Format(FormatAction.Smaller), new("-", Ctrl)),
        (AppCommand.AddLink, new("k", Ctrl)),
        (AppCommand.ClearFormatting, new("\\", Ctrl)),
        (AppCommand.Format(FormatAction.CodeInline), new("i", Ctrl | Shift)),
        (AppCommand.Format(FormatAction.CodeBlock), new("b", Ctrl | Shift)),
        (AppCommand.Format(FormatAction.QuoteIncrease), new("'", Ctrl)),
        (AppCommand.Format(FormatAction.QuoteDecrease), new("'", Ctrl | Alt)),
    ];

    private static ShellStroke Fixed(AppCommand command) => FixedStrokes.First(entry => entry.Command == command).Stroke;

    private sealed class Builder(IShortcutSource set, MenuCommandCenter center)
    {
        private static readonly MenuSeparatorNode Divider = new();

        public MenuGroupNode File() => new("File",
        [
            Item("Add Account…", AppCommand.AddAccount),
            Item("Synchronize Accounts", AppCommand.Synchronize),
            Divider,
            FromSet("New Message", AppCommand.NewMessage),
            Fixed("New Message in Window", AppCommand.NewMessageInWindow),
            Fixed("Open in New Window", AppCommand.OpenInNewWindow),
            Item("New Label…", AppCommand.NewLabel),
            Item("New View…", AppCommand.NewView),
            Fixed("Attach Files…", AppCommand.AttachFiles),
            Divider,
            Item("Export as PDF…", AppCommand.ExportPdf),
            Fixed("Print…", AppCommand.PrintConversation),
            Divider,
            Fixed("Settings…", AppCommand.Settings),
            Item("Exit", AppCommand.Quit),
        ]);

        public MenuGroupNode Edit() => new("Edit",
        [
            FromSet("Message Search", AppCommand.MessageSearch),
            Fixed("Insert Template…", AppCommand.InsertTemplate),
            Item("Include Original Attachments in Reply", AppCommand.IncludeOriginalAttachments),
        ]);

        public MenuGroupNode Format()
        {
            // Apple Mail's set uses Ctrl+] and Ctrl+[ for the next and the previous conversation.
            var indent = new ShellStroke("]", Ctrl);
            var outdent = new ShellStroke("[", Ctrl);
            return new MenuGroupNode("Format",
            [
                Fixed("Bold", AppCommand.Format(FormatAction.Bold)),
                Fixed("Italic", AppCommand.Format(FormatAction.Italic)),
                Fixed("Underline", AppCommand.Format(FormatAction.Underline)),
                Divider,
                Fixed("Bigger", AppCommand.Format(FormatAction.Bigger)),
                Fixed("Smaller", AppCommand.Format(FormatAction.Smaller)),
                Divider,
                Fixed("Add Link…", AppCommand.AddLink),
                Fixed("Clear Formatting", AppCommand.ClearFormatting),
                Divider,
                new MenuGroupNode("Lists",
                [
                    Item("Insert Bulleted List", AppCommand.Format(FormatAction.BulletedList)),
                    Item("Insert Dashed List", AppCommand.Format(FormatAction.DashedList)),
                    Item("Insert Numbered List", AppCommand.Format(FormatAction.NumberedList)),
                ]),
                new MenuGroupNode("Code",
                [
                    Fixed("Inline", AppCommand.Format(FormatAction.CodeInline)),
                    Fixed("Block", AppCommand.Format(FormatAction.CodeBlock)),
                ]),
                Divider,
                new MenuGroupNode("Indentation",
                [
                    Item("Indent", AppCommand.Format(FormatAction.Indent), set.IsMenuStrokeBound(indent) ? null : indent),
                    Item("Outdent", AppCommand.Format(FormatAction.Outdent), set.IsMenuStrokeBound(outdent) ? null : outdent),
                ]),
                new MenuGroupNode("Quote Level",
                [
                    Fixed("Increase", AppCommand.Format(FormatAction.QuoteIncrease)),
                    Fixed("Decrease", AppCommand.Format(FormatAction.QuoteDecrease)),
                ]),
            ]);
        }

        public MenuGroupNode View() => new("View",
        [
            Fixed("Show Original", AppCommand.RawSource),
            Fixed("Expand Messages", AppCommand.ExpandMessages),
            Fixed("Show with Light Background", AppCommand.LightBackground),
            Divider,
            Item("Show Format Bar", AppCommand.ShowFormatBar),
            Fixed("Cc Address Field", AppCommand.CcField),
            Fixed("Bcc Address Field", AppCommand.BccField),
            Divider,
            new MenuGroupNode("Filter",
            [
                Item("Unread", AppCommand.Filter(ListFilter.Unread)),
                Item("Starred", AppCommand.Filter(ListFilter.Starred)),
                Item("Has Attachments", AppCommand.Filter(ListFilter.HasFiles)),
                Item("All", AppCommand.Filter(ListFilter.All)),
            ]),
            Divider,
            Fixed("Hide Sidebar", AppCommand.ToggleSidebar),
            Fixed("Hide Viewing Pane", AppCommand.ToggleViewingPane),
        ]);

        public MenuGroupNode Go(IReadOnlyList<string> accountNames)
        {
            var items = new List<MenuNode>
            {
                FromSet("Inbox", AppCommand.GoInbox),
                FromSet("Starred", AppCommand.GoStarred),
                FromSet("Drafts", AppCommand.GoDrafts),
                FromSet("Sent", AppCommand.GoSent),
                FromSet("All Mail", AppCommand.GoAllMail),
                FromSet("Spam", AppCommand.GoSpam),
                FromSet("Trash", AppCommand.GoTrash),
                Divider,
                FromSet("Next Conversation", AppCommand.NextConversation),
                FromSet("Previous Conversation", AppCommand.PreviousConversation),
                Divider,
                FromSet("Go to Folder…", AppCommand.GoToFolder),
                Divider,
                FromSet("All Accounts", AppCommand.ShowAllAccounts),
            };
            for (var index = 0; index < Math.Min(accountNames.Count, MaxAccountItems); index++)
            {
                items.Add(FromSet(accountNames[index], AppCommand.SwitchAccount(index + 1)));
            }

            return new MenuGroupNode("Go", items);
        }

        public MenuGroupNode Message() => new("Message",
        [
            FromSet("Mark as Unread", AppCommand.MarkUnread),
            Fixed("Mark All as Read", AppCommand.MarkAllRead),
            FromSet("Add Star", AppCommand.Star),
            Item("Mark as Important", AppCommand.MarkImportant),
            Divider,
            FromSet("Archive", AppCommand.Archive),
            FromSet("Move to Trash", AppCommand.Trash),
            Fixed("Report Spam", AppCommand.ReportSpam),
            Divider,
            FromSet("Edit Labels…", AppCommand.EditLabels),
            FromSet("Move to…", AppCommand.MoveTo),
            Divider,
            FromSet("Reply", AppCommand.Reply),
            FromSet("Reply All", AppCommand.ReplyAll),
            FromSet("Forward", AppCommand.Forward),
            Item("Forward as Attachment", AppCommand.ForwardAsAttachment),
            Divider,
            Fixed("Open in Gmail", AppCommand.OpenInGmail),
            Item("Copy Link", AppCommand.CopyLink),
            Item("Copy Gmail Link", AppCommand.CopyGmailLink),
            Divider,
            Item("Filter Messages Like These…", AppCommand.FilterLikeThese),
            Divider,
            Fixed("Send Again", AppCommand.SendAgain),
            Fixed("Send and Archive", AppCommand.SendAndArchive),
        ]);

        public MenuGroupNode ThreadContext() => new("Conversation",
        [
            FromSet("Reply", AppCommand.Reply),
            FromSet("Reply All", AppCommand.ReplyAll),
            FromSet("Forward", AppCommand.Forward),
            Divider,
            FromSet("Archive", AppCommand.Archive),
            FromSet("Move to Trash", AppCommand.Trash),
            FromSet("Mark as Unread", AppCommand.MarkUnread),
            FromSet("Add Star", AppCommand.Star),
            Divider,
            FromSet("Edit Labels…", AppCommand.EditLabels),
            FromSet("Move to…", AppCommand.MoveTo),
            Divider,
            Fixed("Open in New Window", AppCommand.OpenInNewWindow),
        ]);

        public MenuGroupNode HelpMenu() => new("Help",
        [
            Item("FAQs", AppCommand.Help(HelpLink.Faqs)),
            Divider,
            Item("Send Feedback…", AppCommand.Help(HelpLink.Feedback)),
            Item("Contact Support", AppCommand.Help(HelpLink.Support)),
            Divider,
            Item("Acknowledgements", AppCommand.Help(HelpLink.Acknowledgements)),
        ]);

        private MenuItemNode Item(string title, AppCommand command, ShellStroke? stroke = null) =>
            new(title, command, stroke, center.IsEnabled(command));

        private MenuItemNode Fixed(string title, AppCommand command) => Item(title, command, AppMenu.Fixed(command));

        /// <summary>A command whose key comes from the shortcut set.</summary>
        private MenuItemNode FromSet(string title, AppCommand command) => Item(title, command, set.MenuStroke(command));
    }
}
