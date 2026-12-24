using GNative.App.Theming;
using GNative.Core.Mail;
using GNative.Desktop.Mail;
using GNative.Desktop.Shell;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace GNative.App.Shell;

internal sealed partial class ShellHost
{
    /// <summary>The shortcut set in force (Settings > Shortcuts). The default is the Windows table of the three sets.</summary>
    public IShortcutSource Shortcuts => _shortcuts;

    /// <summary>True with the Gmail set: plain keys (J, K, E, G then I…) are commands, so the window's own J and K stand aside.</summary>
    public bool SingleKeysOn => _shortcuts.UsesSingleKeys;

    public void SetShortcuts(IShortcutSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _shortcuts = source;
        _keys.Reset();
        RebuildAccelerators();
    }

    /// <summary>
    /// The commands the main window can do. The screens of the other parts register theirs while they can do them
    /// (archive and trash with the sync part, reply and forward with the composer, Settings with preferences).
    /// </summary>
    private void RegisterCommands()
    {
        var mailboxes = new (AppCommand Command, SystemMailbox Mailbox)[]
        {
            (AppCommand.GoInbox, SystemMailbox.Inbox), (AppCommand.GoStarred, SystemMailbox.Starred), (AppCommand.GoDrafts, SystemMailbox.Drafts),
            (AppCommand.GoSent, SystemMailbox.Sent), (AppCommand.GoAllMail, SystemMailbox.AllMail), (AppCommand.GoSpam, SystemMailbox.Spam),
            (AppCommand.GoTrash, SystemMailbox.Trash),
        };
        foreach (var (command, mailbox) in mailboxes)
        {
            var target = mailbox;
            Center.Register(command, () => _model.SelectMailbox(MailboxSelection.System(target)));
        }

        Center.Register(AppCommand.ShowAllAccounts, () => _model.SelectAccountAtRailIndex(0));
        for (var number = 1; number <= 9; number++)
        {
            var index = number;
            Center.Register(AppCommand.SwitchAccount(number), () => _model.SelectAccountAtRailIndex(index), () => index <= _model.RailAccounts.Count);
        }

        Center.Register(AppCommand.NextConversation, () => _model.MoveFocus(1), () => _model.Entries.Count > 0);
        Center.Register(AppCommand.PreviousConversation, () => _model.MoveFocus(-1), () => _model.Entries.Count > 0);
        Center.Register(AppCommand.GoToFolder, OpenGoToFolder);
        Center.Register(AppCommand.Synchronize, CheckMail);
        Center.Register(AppCommand.NewView, () => NewViewRequested?.Invoke(), () => _model.CanAddView);
        Center.Register(AppCommand.NewMessage, () => Compose(new MailtoDraft()));
        Center.Register(AppCommand.Quit, QuitNow);
        foreach (var filter in Enum.GetValues<ListFilter>())
        {
            var chosen = filter;
            Center.Register(AppCommand.Filter(chosen), () => _model.SetFilter(chosen));
        }

        foreach (var link in Enum.GetValues<HelpLink>())
        {
            var chosen = link;
            Center.Register(AppCommand.Help(chosen), () => OpenUrl(HelpLinks.Address(chosen)));
        }
    }

    // Menus

    /// <summary>Fills the menu of the window's menu button with the current state of every item.</summary>
    public void FillMenu(MenuFlyout flyout) =>
        MenuFlyoutBuilder.FillMenu(flyout, AppMenu.Build(_shortcuts, Center, _model.RailAccounts.Select(account => account.Name).ToList()), Center);

    /// <summary>The right-click menu of a conversation.</summary>
    public MenuFlyout ThreadContextMenu()
    {
        var flyout = new MenuFlyout();
        MenuFlyoutBuilder.FillGroup(flyout, AppMenu.ThreadContextMenu(_shortcuts, Center), Center);
        return flyout;
    }

    // Keys

    private void QueueAccelerators()
    {
        if (_acceleratorsQueued)
        {
            return;
        }

        _acceleratorsQueued = true;
        _ = _dispatcher.TryEnqueue(() =>
        {
            _acceleratorsQueued = false;
            RebuildAccelerators();
        });
    }

    /// <summary>One accelerator per menu item that has a key and something to run it. They sit on the window's root: a key works whether or not a menu was opened.</summary>
    private void RebuildAccelerators()
    {
        foreach (var old in _accelerators)
        {
            _root.KeyboardAccelerators.Remove(old);
        }

        _accelerators.Clear();
        var model = AppMenu.Build(_shortcuts, Center, _model.RailAccounts.Select(account => account.Name).ToList());
        var seen = new HashSet<ShellStroke>();
        foreach (var item in model.AllItems().Where(item => item.Stroke is not null && Center.IsRegistered(item.Command)))
        {
            var stroke = item.Stroke!.Value;
            if (!seen.Add(stroke) || VirtualKeyOf(stroke) is not { } key)
            {
                continue;
            }

            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = ModifiersOf(stroke.Modifiers) };
            var command = item.Command;
            accelerator.Invoked += (_, args) => args.Handled = Center.Perform(command);
            _root.KeyboardAccelerators.Add(accelerator);
            _accelerators.Add(accelerator);
        }
    }

    private static VirtualKeyModifiers ModifiersOf(ShellModifiers modifiers)
    {
        var result = VirtualKeyModifiers.None;
        if (modifiers.HasFlag(ShellModifiers.Ctrl))
        {
            result |= VirtualKeyModifiers.Control;
        }

        if (modifiers.HasFlag(ShellModifiers.Alt))
        {
            result |= VirtualKeyModifiers.Menu;
        }

        if (modifiers.HasFlag(ShellModifiers.Shift))
        {
            result |= VirtualKeyModifiers.Shift;
        }

        return result;
    }

    private static VirtualKey? VirtualKeyOf(ShellStroke stroke)
    {
        if (stroke.IsNamedKey)
        {
            return stroke.Key switch
            {
                ShellStroke.Backspace => VirtualKey.Back,
                ShellStroke.Enter => VirtualKey.Enter,
                ShellStroke.Delete => VirtualKey.Delete,
                ShellStroke.Escape => VirtualKey.Escape,
                _ => null,
            };
        }

        var character = stroke.Key[0];
        return character switch
        {
            >= 'a' and <= 'z' => VirtualKey.A + (character - 'a'),
            >= '0' and <= '9' => VirtualKey.Number0 + (character - '0'),
            ',' => (VirtualKey)0xBC,
            '.' => (VirtualKey)0xBE,
            '/' => (VirtualKey)0xBF,
            '=' => (VirtualKey)0xBB,
            '-' => (VirtualKey)0xBD,
            '[' => (VirtualKey)0xDB,
            ']' => (VirtualKey)0xDD,
            '\\' => (VirtualKey)0xDC,
            '\'' => (VirtualKey)0xDE,
            ';' => (VirtualKey)0xBA,
            _ => null,
        };
    }

    /// <summary>Gmail's single keys. They arrive here only when nothing inside the window handled the key (a text box takes its own typing first).</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || !_shortcuts.UsesSingleKeys)
        {
            return;
        }

        var typed = ShellNative.TypedCharacter((uint)e.Key);
        if (typed is null)
        {
            return;
        }

        var focus = FocusManager.GetFocusedElement(_root.XamlRoot);
        var typing = focus is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or Microsoft.UI.Xaml.Controls.WebView2 || focus is ComboBox { IsEditable: true };
        var context = new KeyContext(KeyWindowRole.Reading, typing ? KeyFocusTarget.TextInput : KeyFocusTarget.Content, HasOpenDialog: _folders.IsOpen);
        if (_keys.Handle(typed, HasCommandModifier(), context))
        {
            e.Handled = true;
        }
    }

    private static bool HasCommandModifier() =>
        IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu);

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // Go to Folder

    private void OpenGoToFolder()
    {
        if (_folders.IsOpen)
        {
            _folders.Close();
            return;
        }

        _folders.Open(_model.FolderChoices());
    }
}
